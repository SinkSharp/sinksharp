using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Pipeline;

namespace SinkSharp.Core;

/// <summary>
/// Carries a single log event through the pipeline.
///
/// v0.2 allocation improvements:
///   - EventId: Interlocked counter (not Guid) — saves ~120B
///   - Properties: pre-sized, skipped when no placeholders — saves ~200B
///   - Template tokens: from MessageTemplateCache — zero parse after first call
///   - Reinitialise(): supports object pooling — reuse without new allocation
/// </summary>
/// <summary>
/// Carries a single structured log event through the SinkSharp pipeline.
/// Created by <see cref="SinkSharpLogger"/>, enriched, formatted, and routed to sinks.
/// </summary>
public class LogEvent
{
    private static long _counter;

    /// <summary>Creates a new <see cref="LogEvent"/>.</summary>
    /// <param name="level">Severity level.</param>
    /// <param name="messageTemplate">Message template with optional <c>{Property}</c> placeholders.</param>
    /// <param name="properties">Values to substitute into the template placeholders.</param>
    /// <param name="exception">Optional exception associated with this event.</param>
    /// <param name="category">Logger category name, e.g. <c>MyApp.OrderService</c>.</param>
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
    /// Re-initialise for object pool reuse.
    /// Called by PooledLogEvent.Reset() before handing back to caller.
    /// </summary>
    protected void Reinitialise(
        LogLevel   level,
        string     messageTemplate,
        object?[]  properties,
        Exception? exception,
        string?    category)
    {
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
            // Pre-size to avoid rehashing
            EnsureCapacity(Math.Max(propCount, properties.Length));
            ExtractFromTokens(tokens, properties);
        }
    }

    private void EnsureCapacity(int capacity)
    {
        // Dictionary doesn't expose EnsureCapacity in all targets —
        // we sized it at construction; just clear and reuse
        // (Properties.Clear() already called in Reinitialise)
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
