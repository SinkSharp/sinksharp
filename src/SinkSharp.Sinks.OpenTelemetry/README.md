# SinkSharp.Sinks.OpenTelemetry

OpenTelemetry OTLP log exporter sink for SinkSharp. Pushes structured log events to any OTel-compatible backend via gRPC or HTTP/Protobuf.

## Install

```bash
dotnet add package SinkSharp.Core --version 1.0.8
dotnet add package SinkSharp.Sinks.OpenTelemetry --version 1.0.0
```

## Quick start

```csharp
builder.Services.AddSinkSharp(options => options
    .WithCorrelationId()
    .WithEnvironment("MyApp", env)
    .WriteTo(new OtlpLogSink(new OtlpLogSinkOptions
    {
        Endpoint    = new Uri("http://localhost:4317"),
        Protocol    = OtlpExportProtocol.Grpc,
        ServiceName = "MyApp",
        DeploymentEnvironment = env,
    })));
```

## Supported backends

| Backend | Endpoint | Auth header |
|---|---|---|
| Datadog | `https://http-intake.logs.datadoghq.com/api/v2/logs` | `dd-api-key` |
| Grafana Tempo | `http://tempo:4317` | — |
| Jaeger | Via OTel collector | — |
| Azure Monitor | Via Azure Monitor OTel distro | — |
| Elasticsearch | Via OTel collector ES exporter | — |
| Self-hosted collector | `http://otelcol:4317` | — |

## LogEvent → OTel LogRecord mapping

| SinkSharp field | OTel field |
|---|---|
| `Level` | `SeverityNumber` + `SeverityText` |
| `RenderedMessage` | `Body` |
| `MessageTemplate` | Attribute: `log.record.original` |
| `Category` | Attribute: `code.namespace` |
| `Properties[]` | Attributes (key-value) |
| `Exception.Message` | Attribute: `exception.message` |
| `Exception.StackTrace` | Attribute: `exception.stacktrace` |
| `Timestamp` | `Timestamp` |
| `CorrelationId` | Attribute: `correlation.id` (+ `trace.id` if 32-char hex) |
