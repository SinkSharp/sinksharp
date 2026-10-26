using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// SinkSharp sink that exports log events to any OpenTelemetry-compatible backend
/// via the OTLP (OpenTelemetry Protocol) exporter.
///
/// <para><b>Supported backends (via standard OTel collector routing):</b></para>
/// <list type="bullet">
/// <item>Datadog — configure <c>dd-api-key</c> header</item>
/// <item>Grafana Tempo — standard gRPC or HTTP/Protobuf endpoint</item>
/// <item>Jaeger — via OTel collector Jaeger exporter</item>
/// <item>Azure Monitor — via Azure Monitor OTel distro</item>
/// <item>Elasticsearch / OpenSearch — via OTel collector ES exporter</item>
/// <item>Any self-hosted OTel collector</item>
/// </list>
///
/// <para><b>Quick start:</b></para>
/// <code>
/// dotnet add package SinkSharp.Sinks.OpenTelemetry
///
/// builder.Services.AddSinkSharp(options => options
///     .WithCorrelationId()
///     .WithEnvironment("MyApp", env)
///     .WriteTo(new OtlpLogSink(new OtlpLogSinkOptions
///     {
///         Endpoint = new Uri("http://localhost:4317"),
///         Protocol = OtlpExportProtocol.Grpc,
///     })));
/// </code>
/// </summary>
public sealed class OtlpLogSink : ISink, IAsyncDisposable
{
    private readonly OtlpLogSinkOptions              _options;
    private readonly BatchLogRecordExportProcessor   _processor;
    private readonly OtlpLogExporter                 _exporter;
    private readonly SemaphoreSlim                   _flushLock = new(1, 1);

    // LogEvent.Level → OTel SeverityNumber (per OTel log data model)
    private static readonly int[] LevelToSeverity =
    [
        1,  // Trace   → TRACE (1)
        5,  // Debug   → DEBUG (5)
        9,  // Info    → INFO  (9)
        13, // Warning → WARN  (13)
        17, // Error   → ERROR (17)
        21, // Critical→ FATAL (21)
    ];

    private static readonly string[] LevelToSeverityText =
    [
        "TRACE", "DEBUG", "INFO", "WARN", "ERROR", "FATAL"
    ];

    /// <inheritdoc/>
    public string Name => "OtlpLog";

    /// <summary>Creates an OTLP log sink with the given options.</summary>
    public OtlpLogSink(OtlpLogSinkOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));

        var exporterOptions = new OtlpExporterOptions
        {
            Endpoint = options.Endpoint,
            Protocol = options.Protocol,
            TimeoutMilliseconds = (int)options.ExportTimeout.TotalMilliseconds,
        };

        // Build header string "key=value,key2=value2"
        if (options.Headers?.Count > 0)
            exporterOptions.Headers = string.Join(",",
                options.Headers.Select(kv => $"{kv.Key}={kv.Value}"));

        _exporter = new OtlpLogExporter(exporterOptions);

        _processor = new BatchLogRecordExportProcessor(
            _exporter,
            maxQueueSize:     options.BatchSize * 4,
            scheduledDelayMilliseconds: (int)options.FlushInterval.TotalMilliseconds,
            maxExportBatchSize: options.BatchSize,
            exporterTimeoutMilliseconds: (int)options.ExportTimeout.TotalMilliseconds);
    }

    /// <inheritdoc/>
    public ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        try
        {
            var record = ToLogRecord(logEvent);
            _processor.OnEnd(record);
        }
        catch (Exception ex)
        {
            // Do not crash the drainer — log to stderr and continue
            Console.Error.WriteLine($"[SinkSharp.OtlpLogSink] Failed to export event: {ex.Message}");
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        await _flushLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _processor.ForceFlush((int)_options.ExportTimeout.TotalMilliseconds);
        }
        finally
        {
            _flushLock.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await FlushAsync().ConfigureAwait(false);
        _processor.Shutdown();
        _processor.Dispose();
        _exporter.Dispose();
        _flushLock.Dispose();
    }

    // ── LogEvent → OTel LogRecord mapping ─────────────────────────────────
    private LogRecord ToLogRecord(LogEvent e)
    {
        var levelIdx      = Math.Clamp((int)e.Level, 0, LevelToSeverity.Length - 1);
        var severityNum   = LevelToSeverity[levelIdx];
        var severityText  = LevelToSeverityText[levelIdx];

        // Build attribute list from SinkSharp properties
        var attrs = new List<KeyValuePair<string, object?>>();

        // Standard OTel log attributes
        attrs.Add(new("code.namespace",        e.Category));
        attrs.Add(new("log.record.original",   e.MessageTemplate));

        // Correlation ID → trace-level attribute (use as trace.id if valid 32-char hex)
        if (!string.IsNullOrEmpty(e.CorrelationId))
        {
            attrs.Add(new("correlation.id", e.CorrelationId));
            // If it looks like a 32-char hex W3C trace ID, also map to trace.id
            if (e.CorrelationId.Length == 32 &&
                e.CorrelationId.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                attrs.Add(new("trace.id", e.CorrelationId));
        }

        // Exception attributes
        if (e.Exception is not null)
        {
            attrs.Add(new("exception.type",       e.Exception.GetType().FullName ?? "Exception"));
            attrs.Add(new("exception.message",    e.Exception.Message));
            attrs.Add(new("exception.stacktrace", e.Exception.StackTrace ?? string.Empty));
        }

        // All SinkSharp structured properties → OTel attributes
        if (e.Properties is { Count: > 0 })
        {
            foreach (var (key, value) in e.Properties)
            {
                // Skip internal $-prefixed keys
                if (key.StartsWith('$')) continue;
                attrs.Add(new(key, value));
            }
        }

        // Service resource attributes from options
        if (!string.IsNullOrEmpty(_options.ServiceName))
            attrs.Add(new("service.name", _options.ServiceName));
        if (!string.IsNullOrEmpty(_options.ServiceVersion))
            attrs.Add(new("service.version", _options.ServiceVersion));
        if (!string.IsNullOrEmpty(_options.DeploymentEnvironment))
            attrs.Add(new("deployment.environment", _options.DeploymentEnvironment));

        return new LogRecord
        {
            Timestamp           = e.Timestamp,
            SeverityNumber      = (global::OpenTelemetry.Logs.LogRecordSeverityNumber)severityNum,
            SeverityText        = severityText,
            Body                = e.RenderedMessage ?? e.MessageTemplate,
            Attributes          = attrs,
        };
    }
}
