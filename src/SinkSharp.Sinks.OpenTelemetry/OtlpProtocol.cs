namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// OTLP export protocol. Controls whether log records are sent over
/// gRPC (port 4317) or HTTP/Protobuf (port 4318).
/// </summary>
public enum OtlpProtocol
{
    /// <summary>
    /// gRPC — binary Protobuf over HTTP/2.
    /// Default port: 4317.
    /// Best for: high-throughput, Jaeger, OTel Collector, Datadog Agent.
    /// </summary>
    Grpc,

    /// <summary>
    /// HTTP/Protobuf — binary Protobuf over HTTP/1.1.
    /// Default port: 4318, path: /v1/logs.
    /// Best for: environments where gRPC is blocked (corporate proxies,
    /// Datadog OTLP intake, New Relic, Honeycomb).
    /// </summary>
    HttpProtobuf,
}
