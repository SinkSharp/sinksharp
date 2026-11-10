namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// Configuration for <see cref="OtlpLogSink"/>.
/// </summary>
public sealed class OtlpLogSinkOptions
{
    /// <summary>
    /// OTLP collector endpoint URI.
    /// <list type="bullet">
    ///   <item>gRPC default:          <c>http://localhost:4317</c></item>
    ///   <item>HTTP/Protobuf default: <c>http://localhost:4318/v1/logs</c></item>
    /// </list>
    /// </summary>
    public Uri Endpoint { get; set; } = new("http://localhost:4317");

    /// <summary>
    /// Export protocol. Default: <see cref="OtlpProtocol.Grpc"/>.
    /// Use <see cref="OtlpProtocol.HttpProtobuf"/> when gRPC is blocked
    /// (corporate proxies, Datadog OTLP HTTP intake, New Relic, Honeycomb).
    /// </summary>
    public OtlpProtocol Protocol { get; set; } = OtlpProtocol.Grpc;

    /// <summary>
    /// Additional HTTP/gRPC metadata headers sent with every export request.
    /// Use for API key authentication:
    /// <code>
    /// // Datadog:
    /// Headers = new() { ["DD-API-KEY"] = config["Datadog:ApiKey"] }
    ///
    /// // New Relic:
    /// Headers = new() { ["api-key"] = config["NewRelic:ApiKey"] }
    ///
    /// // Honeycomb:
    /// Headers = new() {
    ///     ["x-honeycomb-team"]    = config["Honeycomb:ApiKey"],
    ///     ["x-honeycomb-dataset"] = "my-app"
    /// }
    /// </code>
    /// </summary>
    public Dictionary<string, string>? Headers { get; set; }

    /// <summary>
    /// Service name — OTel <c>service.name</c> resource attribute.
    /// Appears in every backend as the service identifier.
    /// </summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// Service version — OTel <c>service.version</c> resource attribute.
    /// </summary>
    public string? ServiceVersion { get; set; }

    /// <summary>
    /// Deployment environment — OTel <c>deployment.environment</c> resource attribute.
    /// e.g. <c>"production"</c>, <c>"staging"</c>, <c>"development"</c>.
    /// </summary>
    public string? DeploymentEnvironment { get; set; }

    /// <summary>
    /// Maximum number of log records sent in a single OTLP export request.
    /// Default: 512. Larger batches reduce round-trip overhead at the cost of
    /// higher memory usage per flush.
    /// </summary>
    public int BatchSize { get; set; } = 512;

    /// <summary>
    /// Maximum time between automatic flushes regardless of batch fill level.
    /// Default: 5 seconds. Error and Critical events always flush immediately.
    /// </summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Per-request export timeout. Default: 10 seconds.
    /// </summary>
    public TimeSpan ExportTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Number of retry attempts on transient export failure.
    /// Default: 3. Retries use exponential back-off (1 s, 2 s, 4 s).
    /// </summary>
    public int RetryCount { get; set; } = 3;
}
