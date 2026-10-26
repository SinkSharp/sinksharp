using OpenTelemetry.Exporter;

namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// Configuration options for <see cref="OtlpLogSink"/>.
/// </summary>
public sealed class OtlpLogSinkOptions
{
    /// <summary>
    /// OTLP collector endpoint URI.
    /// gRPC default: <c>http://localhost:4317</c>
    /// HTTP/Protobuf default: <c>http://localhost:4318/v1/logs</c>
    /// </summary>
    public Uri Endpoint { get; set; } = new("http://localhost:4317");

    /// <summary>
    /// Export protocol. Default: <see cref="OtlpExportProtocol.Grpc"/>.
    /// Use <see cref="OtlpExportProtocol.HttpProtobuf"/> for environments where gRPC is blocked.
    /// </summary>
    public OtlpExportProtocol Protocol { get; set; } = OtlpExportProtocol.Grpc;

    /// <summary>
    /// Additional HTTP headers sent with every export request.
    /// Use for API key authentication:
    /// <code>
    /// Headers = new Dictionary&lt;string, string&gt;
    /// {
    ///     // Datadog:
    ///     ["dd-api-key"] = config["Datadog:ApiKey"],
    ///     // New Relic:
    ///     ["api-key"]    = config["NewRelic:ApiKey"],
    ///     // Honeycomb:
    ///     ["x-honeycomb-team"]    = config["Honeycomb:ApiKey"],
    ///     ["x-honeycomb-dataset"] = "my-app",
    /// }
    /// </code>
    /// </summary>
    public Dictionary<string, string>? Headers { get; set; }

    /// <summary>
    /// Maximum number of log records in a single export batch. Default: 512.
    /// </summary>
    public int BatchSize { get; set; } = 512;

    /// <summary>
    /// How often the exporter flushes pending records even if the batch is not full.
    /// Default: 5 seconds.
    /// </summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Service name stamped as the OTel <c>service.name</c> resource attribute.
    /// If null, the SinkSharp logger category is used.
    /// </summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// Service version stamped as the OTel <c>service.version</c> resource attribute.
    /// </summary>
    public string? ServiceVersion { get; set; }

    /// <summary>
    /// Deployment environment stamped as the OTel <c>deployment.environment</c> resource attribute.
    /// e.g. "production", "staging".
    /// </summary>
    public string? DeploymentEnvironment { get; set; }

    /// <summary>
    /// Export timeout per batch. Default: 10 seconds.
    /// </summary>
    public TimeSpan ExportTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
