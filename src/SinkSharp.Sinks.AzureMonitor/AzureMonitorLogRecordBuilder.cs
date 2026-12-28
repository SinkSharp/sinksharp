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
    public static AzureMonitorLogRecord Build(LogEvent e)
    {
        // Same RenderedMessage-empty fallback every other SinkSharp sink uses — covers events
        // built directly (e.g. SinkSharp.Alerting's synthetic events) rather than through the
        // normal logger call path, where the formatter stage never ran.
        var message = string.IsNullOrEmpty(e.RenderedMessage) ? e.MessageTemplate : e.RenderedMessage;

        return new AzureMonitorLogRecord(
            TimeGenerated: e.Timestamp.UtcDateTime,
            Level:         ToLevelString(e.Level),
            Message:       message,
            Category:      e.Category,
            CorrelationId: e.CorrelationId,
            TraceId:       e.TraceId,
            SpanId:        e.SpanId,
            Exception:     e.Exception?.ToString(),
            // Full property bag, as-is — including CorrelationId/trace.id/span.id, which also
            // appear above as dedicated columns. Same duplication SinkSharp.Sinks.OpenTelemetry's
            // record builder accepts for the same reason: a dedicated column is there for anyone
            // querying/filtering on it directly, while Properties keeps the complete event
            // intact for anyone who'd rather query the raw bag instead.
            Properties: e.Properties.Count == 0 ? null : e.Properties
        );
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
