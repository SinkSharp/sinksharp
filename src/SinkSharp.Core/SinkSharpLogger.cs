using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pool;
using SinkSharp.Core.Queue;
using SinkSharp.Core.Sampling;

namespace SinkSharp.Core;

/// <summary>
/// MEL <see cref="ILogger"/> implementation backed by the SinkSharp async pipeline.
/// Use <see cref="SinkSharpBuilder"/> to create instances.
/// </summary>
public sealed class SinkSharpLogger : ISinkSharpLogger
{
    private readonly string                        _category;
    private readonly AsyncLogQueue                  _queue;
    private readonly LogLevel                      _minimumLevel;
    private readonly SinkSharpLoggerFactory?        _factory;     // null for builder-direct loggers
    private readonly List<Func<LogEvent, bool>>?   _filters;     // #12 — null = no filters
    private readonly ISampler?                         _sampler;     // v1.1 — null = no sampling

    // Caller-thread captures — run in BuildEvent() before the event goes to the queue.
    // Used for HttpContext-dependent values (RequestId, ElapsedMs, RequestPath, UserContext)
    // that must be read on the caller thread because IHttpContextAccessor uses AsyncLocal
    // which is not visible on the background drainer thread.
    // Plain Action<LogEvent> — no HTTP dependency in Core; the caller closes over the accessor.
    private static readonly List<Action<LogEvent>> _callerCaptures = [];
    // volatile int — written once at startup by RegisterCallerCapture, read on every
    // caller thread in BuildEvent(). No lock on the read path — list is append-only
    // at startup, never mutated during logging. Eliminates hot-path lock contention.
    private static volatile int _captureCount;

    private static readonly AsyncLocal<ConcurrentStack<(string Key, object? Value)>>
        _scopeStack = new();

    // Empty array singleton — avoids allocation for zero-property log calls
    private static readonly object?[] _emptyProps = [];

    /// <summary>Creates a logger. Use <see cref="SinkSharpBuilder.BuildLogger"/> instead.</summary>
    public SinkSharpLogger(string category, AsyncLogQueue queue, LogLevel minimumLevel,
        SinkSharpLoggerFactory? factory = null,
        List<Func<LogEvent, bool>>? filters = null,
        ISampler? sampler = null)
    {
        _category     = category;
        _queue        = queue;
        _minimumLevel = minimumLevel;
        _factory      = factory;
        _filters      = filters;
        _sampler      = sampler;
    }

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        var stack = GetStack();
        var depth = stack.Count; // capture BEFORE pushing — see ScopeDisposable.Dispose
        if (state is IEnumerable<KeyValuePair<string, object?>> kvps)
            foreach (var kv in kvps)
                stack.Push((kv.Key, kv.Value));
        return new ScopeDisposable(depth);
    }

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel)
    {
        // #11 — runtime override takes precedence over startup level
        var runtimeLevel = SinkSharpLoggerFactory.GetGlobalLevel();
        var effectiveMin = runtimeLevel == LogLevel.None ? _minimumLevel : runtimeLevel;
        if (logLevel < effectiveMin) return false;

        // v1.1 sampling — Warning / Error / Critical are never sampled; always pass through.
        // Only Debug, Trace, and Information are subject to the sampler.
        if (_sampler is not null && logLevel < LogLevel.Warning)
            return _sampler.ShouldSample(logLevel, _category);

        return true;
    }

    /// <inheritdoc/>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        var message  = formatter(state, exception);
        var logEvent = BuildEvent(logLevel, message, exception, _emptyProps);
        if (!PassesFilters(logEvent)) { ReturnToPool(logEvent); return; }
        _queue.Enqueue(logEvent);
    }

    // ── ISinkSharpLogger overloads — avoid params array allocation ────────

    /// <summary>Log with no structured properties. Zero array allocation.</summary>
    public void Log(LogLevel level, string messageTemplate)
    {
        if (!IsEnabled(level)) return;
        var e = BuildEvent(level, messageTemplate, null, _emptyProps);
        if (!PassesFilters(e)) { ReturnToPool(e); return; }
        _queue.Enqueue(e);
    }

    /// <summary>Log with one structured property. Zero array allocation.</summary>
    public void Log(LogLevel level, string messageTemplate, object? p0)
    {
        if (!IsEnabled(level)) return;
        var e = BuildEvent(level, messageTemplate, null, [p0]);
        if (!PassesFilters(e)) { ReturnToPool(e); return; }
        _queue.Enqueue(e);
    }

    /// <summary>Log with two structured properties.</summary>
    public void Log(LogLevel level, string messageTemplate, object? p0, object? p1)
    {
        if (!IsEnabled(level)) return;
        var e = BuildEvent(level, messageTemplate, null, [p0, p1]);
        if (!PassesFilters(e)) { ReturnToPool(e); return; }
        _queue.Enqueue(e);
    }

    /// <summary>Log with three structured properties.</summary>
    public void Log(LogLevel level, string messageTemplate, object? p0, object? p1, object? p2)
    {
        if (!IsEnabled(level)) return;
        var e = BuildEvent(level, messageTemplate, null, [p0, p1, p2]);
        if (!PassesFilters(e)) { ReturnToPool(e); return; }
        _queue.Enqueue(e);
    }

    /// <summary>Log with N structured properties (params — allocates array).</summary>
    public void Log(LogLevel level, string messageTemplate, params object[] properties)
    {
        if (!IsEnabled(level)) return;
        var e = BuildEvent(level, messageTemplate, null, properties);
        if (!PassesFilters(e)) { ReturnToPool(e); return; }
        _queue.Enqueue(e);
    }

    // #12 — filter evaluation — runs on caller thread before enqueue
    // Returns true if the event should proceed; false if it should be dropped.
    // Dropped events are returned to the pool immediately — zero allocation.
    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private bool PassesFilters(LogEvent e)
    {
        if (_filters is null) return true;
        foreach (var filter in _filters)
            if (!filter(e)) return false;
        return true;
    }

    private static void ReturnToPool(LogEvent e)
    {
        if (e is PooledLogEvent pooled) pooled.ReturnToPool();
    }

    /// <inheritdoc/>
    public ITimedOperation BeginTimedOperation(string operationName)
        => new TimedOperation(operationName, this);

    /// <inheritdoc/>
    public IDisposable PushProperty(string name, object value)
    {
        GetStack().Push((name, value));
        return new PropertyDisposable(GetStack().Count - 1);
    }

    /// <summary>
    /// Registers a delegate that captures values from <c>IHttpContextAccessor</c>
    /// on the caller thread during <c>BuildEvent</c> before the event is enqueued.
    /// The capture delegate closes over whatever context it needs (e.g. IHttpContextAccessor).
    /// Core has no HTTP dependency — callers supply a plain <see cref="Action{LogEvent}"/>.
    /// </summary>
    internal static void RegisterCallerCapture(Action<LogEvent> capture)
    {
        // Lock only on write — startup only, never called during logging.
        // volatile write to _captureCount ensures caller threads see the new capture
        // on their next BuildEvent() call without needing a lock.
        lock (_callerCaptures)
        {
            _callerCaptures.Add(capture);
            _captureCount = _callerCaptures.Count; // volatile write
        }
    }

    /// <summary>
    /// Removes all registered HTTP-context caller captures.
    /// <para>
    /// <b>Call this in test teardown only.</b>  In production (single DI container per process)
    /// captures accumulate naturally at startup and must never be cleared.
    /// In integration test suites that spin up multiple <see cref="SinkSharpLogger"/> instances
    /// per process, captures from previous tests persist because <c>_callerCaptures</c> is a
    /// process-wide static field.  Call this method in your test class <c>Dispose</c> or
    /// <c>[TearDown]</c> to prevent captures from leaking between test runs.
    /// </para>
    /// </summary>
    public static void ClearCallerCaptures()
    {
        lock (_callerCaptures)
        {
            _callerCaptures.Clear();
            _captureCount = 0; // volatile write — drainer thread sees 0 captures immediately
        }
    }

    private LogEvent BuildEvent(LogLevel level, string template,
        Exception? ex, object?[] props)
    {
        // Rent from pool — reuses objects to reduce allocation pressure
        var logEvent = LogEventPool.Shared.Rent(level, template, props, ex, _category);

        // Capture CorrelationId on the caller thread while AsyncLocal is still in scope.
        var corrId = CorrelationContext.Current;
        if (corrId is not null)
            logEvent.Properties["CorrelationId"] = corrId;

        // Same reasoning, same fix, for distributed-trace correlation: Activity.Current is also
        // AsyncLocal-backed ambient state. Previously this was left uncaptured and sinks
        // (KafkaLogSink, SinkSharp.Sinks.OpenTelemetry's OtlpLogRecordBuilder) each read
        // Activity.Current for themselves during EmitAsync — which runs on the background
        // drainer thread, after the caller's `using (activitySource.StartActivity(...))` scope
        // has already disposed. Both sinks were silently seeing null there and omitting
        // trace.id/span.id, with no error, no matter how the activity was created on the caller
        // side. Capturing it here, like CorrelationId, is what actually makes it survive the hop
        // to the drainer thread; see LogEvent.TraceId/SpanId.
        if (Activity.Current is { } activity)
        {
            if (activity.TraceId != default) logEvent.Properties["trace.id"] = activity.TraceId.ToString();
            if (activity.SpanId  != default) logEvent.Properties["span.id"]  = activity.SpanId.ToString();
        }

        // Run caller-thread captures — HttpContext-dependent values captured here
        // before the event goes to the queue. IHttpContextAccessor.HttpContext uses
        // AsyncLocal and is null on the drainer thread.
        // _captureCount is volatile — no lock needed on the read path.
        var captureCount = _captureCount;
        for (var i = 0; i < captureCount; i++)
            _callerCaptures[i](logEvent);

        if (_scopeStack.Value is { IsEmpty: false } stack)
            foreach (var (key, value) in stack)
                logEvent.Properties.TryAdd(key, value);

        return logEvent;
    }

    private static ConcurrentStack<(string, object?)> GetStack()
        => _scopeStack.Value ??= new ConcurrentStack<(string, object?)>();

    private sealed class ScopeDisposable(int depth) : IDisposable
    {
        public void Dispose()
        {
            var stack = _scopeStack.Value;
            if (stack is null) return;
            while (stack.Count > depth) stack.TryPop(out _);
        }
    }

    private sealed class PropertyDisposable(int depth) : IDisposable
    {
        public void Dispose()
        {
            var stack = _scopeStack.Value;
            if (stack is null) return;
            while (stack.Count > depth) stack.TryPop(out _);
        }
    }

    private sealed class TimedOperation : ITimedOperation
    {
        private readonly ISinkSharpLogger _logger;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private string _outcome = "completed";

        /// <summary>Creates a timed operation that logs completion on dispose.</summary>
    /// <param name="name">Operation name logged on start and end.</param>
    /// <param name="logger">Logger to use for start/end messages.</param>
    public TimedOperation(string name, ISinkSharpLogger logger)
        {
            OperationName = name;
            _logger       = logger;
            _logger.Log(LogLevel.Information, "Operation {OperationName} started", name);
        }

        public string   OperationName { get; }
        public TimeSpan Elapsed       => _sw.Elapsed;
        /// <inheritdoc/>
    public void SetOutcome(string outcome) => _outcome = outcome;

        public void Dispose()
        {
            _sw.Stop();
            _logger.Log(LogLevel.Information,
                "Operation {OperationName} {Outcome} in {ElapsedMs}ms",
                OperationName, _outcome, _sw.ElapsedMilliseconds);
        }
    }
}
