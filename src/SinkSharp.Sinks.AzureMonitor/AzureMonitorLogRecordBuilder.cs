using Microsoft.Extensions.Logging;
using SinkSharp.Core;

namespace SinkSharp.Sinks.AzureMonitor;

/// <summary>
/// Converts a SinkSharp <see cref="LogEvent"/> into the flat JSON shape this sink uploads to a
/// Data Collection Rule stream.
///
/// <para>
/// This package doesn't declare or manage the destination table or DCR — those are Azure
/// resources you create yourself (via the portal, ARM/Bicep, or <c>az monitor data-collection
/// rule create</c>). What matters here is that whatever table your DCR's stream feeds has
/// columns the record below can populate. With no transform configured on the DCR (the common
/// case), the table's columns must match these field names and types exactly:
/// </para>
/// <list type="table">
///   <listheader><term>Column</term><description>Type</description></listheader>
///   <item><term>TimeGenerated</term><description>datetime</description></item>
///   <item><term>Level</term><description>string</description></item>
///   <item><term>Message</term><description>string</description></item>
///   <item><term>Category</term><description>string</description></item>
///   <item><term>CorrelationId</term><description>string</description></item>
///   <item><term>TraceId</term><description>string</description></item>
///   <item><term>SpanId</term><description>string</description></item>
///   <item><term>Exception</term><description>string</description></item>
///   <item><term>Properties</term><description>dynamic</description></item>
/// </list>
/// <para>
/// If you'd rather keep your own table's column names or types, add a KQL transform to the DCR
/// that remaps this shape — the transform runs before the data reaches the table, so this
/// sink's JSON never has to match your table directly.
/// </para>
/// </summary>
internal static class AzureMonitorLogRecordBuilder
{
    public static AzureMonitorLogRecord Build(LogEvent e, int? maxFieldLength = 32_000)
    {
        // Same RenderedMessage-empty fallback every other SinkSharp sink uses — covers events
        // built directly (e.g. SinkSharp.Alerting's synthetic events) rather than through the
        // normal logger call path, where the formatter stage never ran.
        var message = string.IsNullOrEmpty(e.RenderedMessage) ? e.MessageTemplate : e.RenderedMessage;

        return new AzureMonitorLogRecord(
            TimeGenerated: e.Timestamp.UtcDateTime,
            Level:         ToLevelString(e.Level),
            Message:       Truncate(message, maxFieldLength) ?? message,
            Category:      e.Category,
            CorrelationId: e.CorrelationId,
            TraceId:       e.TraceId,
            SpanId:        e.SpanId,
            Exception:     Truncate(e.Exception?.ToString(), maxFieldLength),
            // Full property bag — including CorrelationId/trace.id/span.id, which also appear
            // above as dedicated columns. Same duplication SinkSharp.Sinks.OpenTelemetry's record
            // builder accepts for the same reason: a dedicated column is there for anyone
            // querying/filtering on it directly, while Properties keeps the complete event intact
            // for anyone who'd rather query the raw bag instead.
            //
            // Always copied into a NEW dictionary here, never passed through by reference: e is a
            // PooledLogEvent, and LogPipeline returns it to the pool (Properties.Clear(), then
            // reused for the next log call) as soon as every sink's EmitAsync returns — which for
            // this sink is as soon as the record lands in its local buffer, well before the batch
            // is actually uploaded. Holding e.Properties by reference here meant a buffered
            // record's Properties could silently turn into a *different*, later event's data (or
            // an empty dictionary) by the time it was finally serialized and uploaded.
            Properties: BuildProperties(e.Properties, maxFieldLength)
        );
    }

    private static Dictionary<string, object?>? BuildProperties(
        Dictionary<string, object?> properties, int? maxFieldLength)
    {
        if (properties.Count == 0) return null;

        var copy = new Dictionary<string, object?>(properties.Count);
        foreach (var (k, v) in properties)
            copy[k] = v is string s ? (Truncate(s, maxFieldLength) ?? s) : v;
        return copy;
    }

    // Truncates to maxLength characters with a visible marker, rather than silently cutting the
    // field or letting an oversized value reach Log Analytics' own per-column limit. Null
    // maxLength (or a value already within budget) returns the original string unchanged.
    //
    // Guarantees the result is never longer than maxLength, even when maxLength is smaller than
    // the marker itself — a naive "keep = max - suffix.Length" goes negative there (clamped to 0
    // by Math.Max), which used to mean the result was just the UNTRUNCATED suffix, silently
    // longer than the configured max. Caught by a test using a deliberately tiny MaxFieldLength
    // (10) to keep the test fast — at the real default (32,000) this edge case never comes up,
    // but the guarantee should hold regardless of what's configured.
    private static string? Truncate(string? value, int? maxLength)
    {
        if (value is null || maxLength is not { } max) return value;
        if (max < 0) max = 0;
        if (value.Length <= max) return value;

        const string suffix = "…(truncated)";
        if (max <= suffix.Length)
            return suffix.Length == max ? suffix : suffix[..max];

        var keep = max - suffix.Length;
        return string.Concat(value.AsSpan(0, keep), suffix);
    }

    private static string ToLevelString(LogLevel level) => level switch
    {
        LogLevel.Trace       => "Trace",
        LogLevel.Debug       => "Debug",
        LogLevel.Information => "Information",
        LogLevel.Warning     => "Warning",
        LogLevel.Error       => "Error",
        LogLevel.Critical    => "Critical",
        _                    => "None",
    };
}

/// <summary>
/// One row uploaded to the configured Data Collection Rule stream. Field names are PascalCase
/// to match standard Log Analytics / Azure Monitor custom-table column-naming convention; adjust
/// your DCR transform if your table uses different names.
///
/// <para>
/// Public (unlike <see cref="AzureMonitorLogRecordBuilder"/> itself, which stays internal) so
/// an <see cref="AzureMonitorSinkOptions.OnUploadError"/> handler can deserialize
/// <c>LogsUploadFailedEventArgs.FailedLogs</c> back into this shape if it wants to, and so tests
/// can assert on what gets uploaded without needing <c>InternalsVisibleTo</c>.
/// </para>
/// </summary>
public sealed record AzureMonitorLogRecord(
    DateTime                     TimeGenerated,
    string                       Level,
    string                       Message,
    string                       Category,
    string?                      CorrelationId,
    string?                      TraceId,
    string?                      SpanId,
    string?                      Exception,
    Dictionary<string, object?>? Properties
);
