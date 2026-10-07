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
///   4. Route    — fan out to all sinks
///   5. Pool     — return PooledLogEvent to pool after all sinks done
/// </summary>
public sealed class LogPipeline
{
    private readonly List<IEnricher> _enrichers;
    private readonly List<ISink>     _sinks;
    private readonly IFormatter      _formatter;
    private readonly bool            _hasPiiMasking;
    private readonly Task[]?         _taskBuffer; // pre-allocated for multi-sink

    /// <summary>Creates a log pipeline with the specified enrichers, sinks, and formatter.</summary>
    public LogPipeline(
        LogLevel               minimumLevel, // kept for API compat
        IEnumerable<IEnricher> enrichers,
        IEnumerable<ISink>     sinks,
        IFormatter             formatter)
    {
        _enrichers     = enrichers.ToList();
        _sinks         = sinks.ToList();
        _formatter     = formatter;
        _hasPiiMasking = _enrichers.Any(e => e is PiiMaskingEnricher);

        if (_sinks.Count > 1)
            _taskBuffer = new Task[_sinks.Count];
    }

    /// <summary>Runs the full pipeline: enrich → format → fan-out to all sinks.</summary>
    public async ValueTask ProcessAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        // 1. Enrich
        var bag = new PropertyBag(logEvent.Properties);
        foreach (var enricher in _enrichers)
            enricher.Enrich(logEvent, bag);

        // 2. Format — uses cached tokens, zero parse cost
        logEvent.RenderedMessage = _formatter.Format(logEvent);

        // 3. Mask rendered message (catches PII in template literals)
        if (_hasPiiMasking && logEvent.RenderedMessage.Length > 0)
            logEvent.RenderedMessage = PiiMaskingEnricher.Mask(logEvent.RenderedMessage);

        // 4. Route to sinks
        switch (_sinks.Count)
        {
            case 0:
                break;
            case 1:
                await _sinks[0].EmitAsync(logEvent, ct);
                break;
            default:
                for (var i = 0; i < _sinks.Count; i++)
                    _taskBuffer![i] = _sinks[i].EmitAsync(logEvent, ct).AsTask();
                await Task.WhenAll(_taskBuffer!);
                break;
        }

        // 5. Return to pool if pooled
        if (logEvent is PooledLogEvent pooled)
            pooled.ReturnToPool();
    }

    /// <summary>Flushes all sinks, ensuring any buffered data is written.</summary>
    public async ValueTask FlushAllAsync(CancellationToken ct = default)
    {
        foreach (var sink in _sinks)
            await sink.FlushAsync(ct);
    }
}
