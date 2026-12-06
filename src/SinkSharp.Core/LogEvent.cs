using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Pipeline;

namespace SinkSharp.Core;

/// <summary>
/// Carries a single log event through the pipeline.
///
/// Allocation strategy:
///   - Properties Dictionary: allocated at construction with capacity=0 (tiny header, no Entry[]).
///     Enrichers reuse it on pool return via Clear() — no re-allocation per event.
///   - EnsureCapacity called before ExtractFromTokens to avoid rehash on first Add().
///   - EventId: Interlocked counter (not Guid) — saves ~120B per event.
///   - Template tokens: from MessageTemplateCache — zero parse cost after first call.
///   - Reinitialise(): supports object pooling — reuse without new heap allocation.
/// </summary>
public class LogEvent
{
    private static long _counter;

    /// <summary>Creates a new <see cref="LogEvent"/>.</summary>
    public LogEvent(
        LogLevel   level,
        string     messageTemplate,
        object?[]  properties,
        Exception? exception,
        string?    category)
    {
        Properties = new Dictionary<string, object?>(0);
        Initialise(level, messageTemplate, properties, exception, category);
    }

    /// <summary>Unique monotonically-increasing event ID.</summary>
    public string             EventId         { get; private set; } = string.Empty;
    /// <summary>UTC timestamp when the event was created.</summary>
    public DateTimeOffset     Timestamp       { get; private set; }
    /// <summary>Severity level of this event.</summary>
    public LogLevel           Level           { get; private set; }
    /// <summary>Original message template, e.g. <c>"Order {OrderId} placed"</c>.</summary>
    public string             MessageTemplate { get; private set; } = string.Empty;
    /// <summary>Rendered message with property values substituted. Set by the formatter.</summary>
    public string             RenderedMessage { get; internal set; } = string.Empty;
    /// <summary>Exception associated with this event, or <c>null</c>.</summary>
    public Exception?         Exception       { get; private set; }
    /// <summary>Logger category name, typically the fully-qualified class name.</summary>
    public string             Category        { get; private set; } = string.Empty;
    /// <summary>Structured properties extracted from the message template and added by enrichers.</summary>
    public Dictionary<string, object?> Properties { get; }

    /// <summary>Correlation ID from <see cref="Enrichers.CorrelationContext"/>, if set.</summary>
    public string? CorrelationId => GetString("CorrelationId");
    /// <summary>Environment name added by <see cref="Enrichers.EnvironmentEnricher"/>, if configured.</summary>
    public string? Environment   => GetString("Environment");
    /// <summary>Machine name added by <see cref="Enrichers.EnvironmentEnricher"/>, if configured.</summary>
    public string? MachineName   => GetString("MachineName");

    /// <summary>
    /// Trace ID of the <see cref="System.Diagnostics.Activity"/> that was
    /// <see cref="System.Diagnostics.Activity.Current"/> on the caller thread when this event was
    /// created, if one was active; <c>null</c> otherwise.
    /// </summary>
    /// <remarks>
    /// Captured once, synchronously, at creation time (see <c>SinkSharp.Core.SinkSharpLogger.BuildEvent</c>)
    /// for the same reason <see cref="CorrelationId"/> is: <see cref="System.Diagnostics.Activity.Current"/>
    /// is <c>AsyncLocal</c>-backed ambient state, and the <c>using</c> scope that set it has typically
    /// already been disposed by the time this event reaches a sink on the background drainer thread. A
    /// sink that instead reads <see cref="System.Diagnostics.Activity.Current"/> itself during
    /// <c>EmitAsync</c> will almost always see <c>null</c> there, not the activity that was active when
    /// the log call was made — this property is what sinks should read instead.
    /// </remarks>
    public string? TraceId => GetString("trace.id");

    /// <summary>
    /// Span ID of the <see cref="System.Diagnostics.Activity"/> that was
    /// <see cref="System.Diagnostics.Activity.Current"/> on the caller thread when this event was
    /// created, if one was active; <c>null</c> otherwise. See the remarks on <see cref="TraceId"/>.
    /// </summary>
    public string? SpanId => GetString("span.id");

    /// <summary>
    /// Re-initialise for object pool reuse without re-allocation.
    /// Called by PooledLogEvent.Reset() before returning to caller.
    /// Keeps the existing Dictionary instance — clears contents without deallocation.
    /// </summary>
    protected void Reinitialise(
        LogLevel   level,
        string     messageTemplate,
        object?[]  properties,
        Exception? exception,
        string?    category)
    {
        // Clear contents but keep Dictionary alive — Entry[] retained, no re-allocation.
        Properties.Clear();
        RenderedMessage = string.Empty;
        Initialise(level, messageTemplate, properties, exception, category);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Initialise(
        LogLevel   level,
        string     messageTemplate,
        object?[]  properties,
        Exception? exception,
        string?    category)
    {
        Level           = level;
        MessageTemplate = messageTemplate;
        Exception       = exception;
        Category        = category ?? string.Empty;
        Timestamp       = DateTimeOffset.UtcNow;
        EventId         = Interlocked.Increment(ref _counter).ToString();

        if (properties.Length > 0 && messageTemplate.Contains('{'))
        {
            var tokens    = MessageTemplateCache.GetOrParse(messageTemplate);
            var propCount = CountPropertyTokens(tokens);
            var capacity  = Math.Max(propCount, properties.Length);
            // Pre-size with exact capacity to avoid rehash on first Add().
            Properties.EnsureCapacity(capacity);
            ExtractFromTokens(tokens, properties);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private string? GetString(string key) =>
        Properties.TryGetValue(key, out var v) ? v?.ToString() : null;

    private void ExtractFromTokens(TemplateToken[] tokens, object?[] values)
    {
        var vi = 0;
        foreach (var token in tokens)
        {
            if (!token.IsProperty) continue;
            if (vi >= values.Length) break;
            Properties.TryAdd(token.Value, values[vi++]);
        }
        while (vi < values.Length)
        {
            Properties.TryAdd($"Arg{vi}", values[vi]);
            vi++;
        }
    }

    private static int CountPropertyTokens(TemplateToken[] tokens)
    {
        var n = 0;
        foreach (var t in tokens) if (t.IsProperty) n++;
        return n;
    }
}
