using Microsoft.Extensions.Logging;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pool;

namespace SinkSharp.Core.Pipeline;

/// <summary>
/// Orchestrates the full pipeline on the background drainer thread:
///   1. Enrich   — add properties (correlation, env, PII mask)
///   2. Format   — render message template (uses cached tokens)
///   3. PII mask — mask rendered message
///   4. Route    — fan out to sinks whose per-sink minimum level is satisfied
///   5. Pool     — return PooledLogEvent to pool after all sinks done
/// </summary>
public sealed class LogPipeline
{
    private readonly List<IEnricher>              _enrichers;
    private readonly List<Func<LogEvent, bool>?>? _enricherGuards; // parallel to _enrichers; null entry = always run (#8)
    private readonly List<ISink>                  _sinks;
    private readonly LogLevel[]                   _sinkLevels;     // parallel to _sinks; LogLevel.None = no guard
    private readonly IFormatter                   _formatter;
    private readonly bool                         _hasPiiMasking;
    private readonly Task[]?                      _taskBuffer;     // pre-allocated for multi-sink

    // Volatile count — written once at startup by RegisterEnricher, read every event on drainer thread.
    // No lock needed on the read path: list is append-only at startup, never mutated during logging.
    // volatile ensures drainer thread sees the latest count without a memory barrier on every read.
    private volatile int _enricherCount;

    /// <summary>Creates a log pipeline with the specified enrichers, sinks, and formatter.</summary>
    public LogPipeline(
        LogLevel               minimumLevel,
        IEnumerable<IEnricher> enrichers,
        IEnumerable<ISink>     sinks,
        IFormatter             formatter)
        : this(minimumLevel, enrichers, sinks, sinkLevels: null, formatter, enricherGuards: null)
    { }

    /// <summary>
    /// Creates a log pipeline with per-sink minimum levels and optional conditional enrichers.
    /// <paramref name="sinkLevels"/> is parallel to <paramref name="sinks"/>.
    /// <paramref name="enricherGuards"/> is parallel to <paramref name="enrichers"/>; null entry = always run.
    /// </summary>
    public LogPipeline(
        LogLevel                       minimumLevel,
        IEnumerable<IEnricher>         enrichers,
        IEnumerable<ISink>             sinks,
        LogLevel[]?                    sinkLevels,
        IFormatter                     formatter,
        List<Func<LogEvent, bool>?>?   enricherGuards = null)
    {
        _enrichers      = enrichers.ToList();
        _enricherGuards = enricherGuards;
        _sinks          = sinks.ToList();
        _formatter      = formatter;
        _hasPiiMasking  = _enrichers.Any(e => e is PiiMaskingEnricher);
        _enricherCount  = _enrichers.Count;

        // Build the per-sink level guard array (LogLevel.None = pass-through).
        _sinkLevels = new LogLevel[_sinks.Count];
        if (sinkLevels is not null)
        {
            for (var i = 0; i < _sinks.Count && i < sinkLevels.Length; i++)
                _sinkLevels[i] = sinkLevels[i];
        }

        if (_sinks.Count > 1)
            _taskBuffer = new Task[_sinks.Count];
    }

    /// <summary>Runs the full pipeline: enrich → format → fan-out to all eligible sinks.</summary>
    public async ValueTask ProcessAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        // 1. Enrich — respects per-enricher conditional guard (#8)
        // _enricherCount is volatile — written once at startup by RegisterEnricher,
        // read here on the drainer thread with no lock. The list is append-only at
        // startup and never mutated during logging, so no synchronisation is needed
        // on the read path. This eliminates the lock contention that appeared at 8+
        // threads in benchmarks.
        var bag = new PropertyBag(logEvent);
        var enricherCount = _enricherCount;
        for (var i = 0; i < enricherCount; i++)
        {
            var guard = _enricherGuards?[i];
            if (guard is null || guard(logEvent))
                _enrichers[i].Enrich(logEvent, bag);
        }

        // 2. Format — uses cached tokens, zero parse cost
        logEvent.RenderedMessage = _formatter.Format(logEvent);

        // 3. Mask rendered message (catches PII in template literals)
        if (_hasPiiMasking && logEvent.RenderedMessage.Length > 0)
            logEvent.RenderedMessage = PiiMaskingEnricher.Mask(logEvent.RenderedMessage);

        // 4. Route to sinks — respect per-sink minimum level.
        // LogLevel.None (6) is the sentinel for "no guard" — always pass through.
        switch (_sinks.Count)
        {
            case 0:
                break;

            case 1:
                if (Passes(logEvent.Level, _sinkLevels[0]))
                    await _sinks[0].EmitAsync(logEvent, ct);
                break;

            default:
                // Build task list for sinks that pass their level guard.
                var taskCount = 0;
                for (var i = 0; i < _sinks.Count; i++)
                {
                    if (Passes(logEvent.Level, _sinkLevels[i]))
                        _taskBuffer![taskCount++] = _sinks[i].EmitAsync(logEvent, ct).AsTask();
                }
                if (taskCount == 1)
                    await _taskBuffer![0];
                else if (taskCount > 1)
                    await Task.WhenAll(_taskBuffer![..taskCount]);
                break;
        }

        // 5. Return to pool if pooled
        if (logEvent is PooledLogEvent pooled)
            pooled.ReturnToPool();
    }

    /// <summary>
    /// Adds an enricher to the pipeline after construction.
    /// Thread-safe — uses a lock so drainer thread never sees a partial list.
    /// For HTTP context enrichers (RequestId, ElapsedMs, RequestPath, UserContext)
    /// use <see cref="RegisterHttpContextEnricher"/> instead — those must capture
    /// on the caller thread, not the drainer thread.
    /// </summary>
    public void RegisterEnricher(IEnricher enricher, Func<LogEvent, bool>? when = null)
    {
        // Lock only on write — startup only, never called during logging.
        // After adding, update the volatile count so the drainer thread sees the new enricher
        // on its next event without needing a lock on its read path.
        lock (_enrichers)
        {
            _enrichers.Add(enricher);
            if (_enricherGuards is not null)
                _enricherGuards.Add(when);
            _enricherCount = _enrichers.Count; // volatile write — drainer sees it immediately
        }
    }

    /// <summary>
    /// Registers a caller-thread capture for HTTP context values (RequestId, ElapsedMs,
    /// RequestPath, UserContext etc.). The <paramref name="capture"/> delegate runs on
    /// the HTTP request thread inside <c>BuildEvent</c> — before the event is enqueued —
    /// so it can safely read <c>IHttpContextAccessor.HttpContext</c> which uses AsyncLocal
    /// and is null on the background drainer thread.
    /// The accessor is closed over in the lambda; Core has no HTTP dependency.
    /// </summary>
    public static void RegisterHttpContextEnricher(Action<LogEvent> capture)
        => SinkSharpLogger.RegisterCallerCapture(capture);

    /// <summary>
    /// Returns true if <paramref name="eventLevel"/> satisfies the per-sink guard.
    /// <see cref="LogLevel.None"/> is the sentinel for "no guard" — always passes.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool Passes(LogLevel eventLevel, LogLevel sinkLevel)
        => sinkLevel == LogLevel.None || eventLevel >= sinkLevel;

    /// <summary>Flushes all sinks, ensuring any buffered data is written.</summary>
    public async ValueTask FlushAllAsync(CancellationToken ct = default)
    {
        foreach (var sink in _sinks)
            await sink.FlushAsync(ct);
    }
}
