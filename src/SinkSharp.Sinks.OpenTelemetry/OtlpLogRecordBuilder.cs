using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;

namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// Converts a SinkSharp <see cref="LogEvent"/> into an OTLP-compatible
/// dictionary representation for Protobuf serialisation.
///
/// <para>
/// Mapping follows the OpenTelemetry Log Data Model specification:
/// https://opentelemetry.io/docs/specs/otel/logs/data-model/
/// </para>
///
/// <para><b>Field mapping:</b></para>
/// <list type="table">
///   <listheader><term>SinkSharp field</term><description>OTel LogRecord field</description></listheader>
///   <item><term>Timestamp</term><description>TimeUnixNano (UTC nanoseconds since epoch)</description></item>
///   <item><term>Level</term><description>SeverityNumber + SeverityText</description></item>
///   <item><term>RenderedMessage</term><description>Body (StringValue)</description></item>
///   <item><term>MessageTemplate</term><description>Attributes["log.record.original"]</description></item>
///   <item><term>Category</term><description>Attributes["code.namespace"]</description></item>
///   <item><term>CorrelationId</term><description>Attributes["correlation.id"] + TraceId if 32-char hex</description></item>
///   <item><term>Properties[]</term><description>Attributes (all key/value pairs)</description></item>
///   <item><term>Exception.GetType()</term><description>Attributes["exception.type"]</description></item>
///   <item><term>Exception.Message</term><description>Attributes["exception.message"]</description></item>
///   <item><term>Exception.ToString()</term><description>Attributes["exception.stacktrace"]</description></item>
///   <item><term>Activity.Current.TraceId</term><description>TraceId (links log to active span)</description></item>
///   <item><term>Activity.Current.SpanId</term><description>SpanId</description></item>
/// </list>
/// </summary>
internal static class OtlpLogRecordBuilder
{
    /// <summary>
    /// Builds a flat attribute dictionary from a <see cref="LogEvent"/>.
    /// The dictionary is consumed by <see cref="OtlpExporter"/> to construct
    /// the Protobuf <c>LogRecord</c> message.
    /// </summary>
    internal static OtlpLogRecord Build(LogEvent e)
    {
        var attrs = new Dictionary<string, object?>(e.Properties.Count + 8);

        // Message template — queryable in Grafana, Datadog, Jaeger
        if (!string.IsNullOrEmpty(e.MessageTemplate))
            attrs["log.record.original"] = e.MessageTemplate;

        // Logger category — maps to code.namespace per OTel semantic conventions
        if (!string.IsNullOrEmpty(e.Category))
            attrs["code.namespace"] = e.Category;

        // CorrelationId — first-class OTel attribute; also mapped to TraceId
        // if it looks like a 32-char hex trace ID (W3C traceparent format)
        var corrId = e.CorrelationId;
        if (!string.IsNullOrEmpty(corrId))
        {
            attrs["correlation.id"] = corrId;

            // If CorrelationId is a valid 128-bit hex trace ID, surface it as
            // the standard OTel trace.id attribute so backends can correlate
            // logs with traces automatically
            if (corrId.Length == 32 && IsHex(corrId))
                attrs["trace.id"] = corrId;
        }

        // Active span context — links log record to the current distributed trace.
        //
        // (2026-12-04) This used to read Activity.Current directly, right here. That's wrong:
        // Build() runs on the background drainer thread, by which point the caller's
        // `using (activitySource.StartActivity(...))` scope has already disposed — Activity.Current
        // is AsyncLocal-backed and does not survive that hop, so this was always null here and
        // silently never fired, regardless of whether the caller had an active Activity.
        // SinkSharp.Sinks.Kafka's KafkaLogSink had the identical bug for the same reason. Fixed at
        // the source: Activity.Current is now captured on the CALLER thread in
        // SinkSharpLogger.BuildEvent (the same place and reason CorrelationId is), and carried on
        // the event as e.TraceId/e.SpanId. Set it here, before the Properties foreach below, so it
        // still overrides the CorrelationId-derived trace.id fallback above exactly as before when
        // a real Activity was active.
        if (e.TraceId is { } traceId) attrs["trace.id"] = traceId;
        if (e.SpanId  is { } spanId)  attrs["span.id"]  = spanId;

        // All enricher properties — CorrelationId, UserId, RequestPath, ElapsedMs,
        // AppName, Environment, MachineName, and any custom enricher values
        foreach (var kv in e.Properties)
            attrs[kv.Key] = kv.Value;

        // Exception attributes — OTel semantic conventions for exceptions
        if (e.Exception is not null)
        {
            attrs["exception.type"]       = e.Exception.GetType().FullName ?? e.Exception.GetType().Name;
            attrs["exception.message"]    = e.Exception.Message;
            attrs["exception.stacktrace"] = e.Exception.ToString();
        }

        return new OtlpLogRecord(
            TimeUnixNano:   ToUnixNano(e.Timestamp),
            SeverityNumber: ToSeverityNumber(e.Level),
            SeverityText:   ToSeverityText(e.Level),
            Body:           e.RenderedMessage ?? e.MessageTemplate,
            Attributes:     attrs
        );
    }

    // ── Severity mapping ──────────────────────────────────────────────────────
    // OTel SeverityNumber: https://opentelemetry.io/docs/specs/otel/logs/data-model/#field-severitynumber
    private static int ToSeverityNumber(LogLevel level) => level switch
    {
        LogLevel.Trace       => 1,   // TRACE
        LogLevel.Debug       => 5,   // DEBUG
        LogLevel.Information => 9,   // INFO
        LogLevel.Warning     => 13,  // WARN
        LogLevel.Error       => 17,  // ERROR
        LogLevel.Critical    => 21,  // FATAL
        _                    => 0,   // UNSPECIFIED
    };

    private static string ToSeverityText(LogLevel level) => level switch
    {
        LogLevel.Trace       => "TRACE",
        LogLevel.Debug       => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning     => "WARN",
        LogLevel.Error       => "ERROR",
        LogLevel.Critical    => "FATAL",
        _                    => "UNSPECIFIED",
    };

    private static ulong ToUnixNano(DateTimeOffset dt)
        => (ulong)(dt.ToUnixTimeMilliseconds() * 1_000_000L);

    private static bool IsHex(string s)
    {
        foreach (var c in s)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        return true;
    }
}

/// <summary>
/// Intermediate representation of an OTLP LogRecord before Protobuf serialisation.
/// Passed from <see cref="OtlpLogRecordBuilder"/> to <see cref="OtlpExporter"/>.
/// </summary>
internal sealed record OtlpLogRecord(
    ulong                        TimeUnixNano,
    int                          SeverityNumber,
    string                       SeverityText,
    string                       Body,
    Dictionary<string, object?>  Attributes
);
