using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pool;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core;

/// <summary>
/// MEL <see cref="ILogger"/> implementation backed by the SinkSharp async pipeline.
/// Use <see cref="SinkSharpBuilder"/> to create instances.
/// </summary>
public sealed class SinkSharpLogger : ISinkSharpLogger
{
    private readonly string       _category;
    private readonly AsyncLogQueue _queue;
    private readonly LogLevel     _minimumLevel;

    private static readonly AsyncLocal<ConcurrentStack<(string Key, object? Value)>>
        _scopeStack = new();

    // FIX 2: Empty array singleton — avoids allocation for zero-property log calls
    private static readonly object?[] _emptyProps = [];

    /// <summary>Creates a logger. Use <see cref="SinkSharpBuilder.BuildLogger"/> instead.</summary>
    public SinkSharpLogger(string category, AsyncLogQueue queue, LogLevel minimumLevel)
    {
        _category     = category;
        _queue        = queue;
        _minimumLevel = minimumLevel;
    }

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        if (state is IEnumerable<KeyValuePair<string, object?>> kvps)
            foreach (var kv in kvps)
                GetStack().Push((kv.Key, kv.Value));
        return new ScopeDisposable(GetStack().Count);
    }

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => logLevel >= _minimumLevel;

    /// <inheritdoc/>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        var message  = formatter(state, exception);
        var logEvent = BuildEvent(logLevel, message, exception, _emptyProps);
        _queue.Enqueue(logEvent);
    }

    // ── ISinkSharpLogger overloads — FIX 2: avoid params array allocation ──

    /// <summary>Log with no structured properties. Zero array allocation.</summary>
    public void Log(LogLevel level, string messageTemplate)
    {
        if (!IsEnabled(level)) return;
        _queue.Enqueue(BuildEvent(level, messageTemplate, null, _emptyProps));
    }

    /// <summary>Log with one structured property. Zero array allocation.</summary>
    public void Log(LogLevel level, string messageTemplate, object? p0)
    {
        if (!IsEnabled(level)) return;
        _queue.Enqueue(BuildEvent(level, messageTemplate, null, [p0]));
    }

    /// <summary>Log with two structured properties.</summary>
    public void Log(LogLevel level, string messageTemplate, object? p0, object? p1)
    {
        if (!IsEnabled(level)) return;
        _queue.Enqueue(BuildEvent(level, messageTemplate, null, [p0, p1]));
    }

    /// <summary>Log with three structured properties.</summary>
    public void Log(LogLevel level, string messageTemplate, object? p0, object? p1, object? p2)
    {
        if (!IsEnabled(level)) return;
        _queue.Enqueue(BuildEvent(level, messageTemplate, null, [p0, p1, p2]));
    }

    /// <summary>Log with N structured properties (params — allocates array).</summary>
    public void Log(LogLevel level, string messageTemplate, params object[] properties)
    {
        if (!IsEnabled(level)) return;
        _queue.Enqueue(BuildEvent(level, messageTemplate, null, properties));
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

    private LogEvent BuildEvent(LogLevel level, string template,
        Exception? ex, object?[] props)
    {
        // Rent from pool — reuses objects to reduce allocation pressure
        var logEvent = LogEventPool.Shared.Rent(level, template, props, ex, _category);

        // Capture CorrelationId HERE on the caller thread while AsyncLocal is still in scope.
        // The drainer thread runs on a different thread pool thread and cannot see AsyncLocal values.
        var corrId = CorrelationContext.Current;
        if (corrId is not null)
            logEvent.Properties["CorrelationId"] = corrId;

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
