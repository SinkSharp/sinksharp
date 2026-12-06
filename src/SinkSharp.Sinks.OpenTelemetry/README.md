# SinkSharp.Sinks.OpenTelemetry

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.OpenTelemetry.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.OpenTelemetry)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Send fully-enriched, PII-masked SinkSharp log events to any OpenTelemetry backend via binary Protobuf OTLP — Jaeger, Grafana Loki, Datadog, New Relic, Honeycomb, Azure Monitor, or any self-hosted OTel Collector. One sink, one config object, any backend.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.OpenTelemetry
```

## Quick start — 3 steps

```csharp
// Step 1: configure OtlpLogSinkOptions (logs + traces share the same endpoint)
var otlpOptions = new OtlpLogSinkOptions
{
    Endpoint              = new Uri("http://localhost:4317"),
    Protocol              = OtlpProtocol.Grpc,
    ServiceName           = "MyApp",
    ServiceVersion        = "1.0.0",
    DeploymentEnvironment = env,
};

// Step 2: SinkSharp pipeline — OtlpLogSink receives events after enrichment and PII masking
builder.Services.AddSinkSharp(options => options
    .WithCorrelationId()           // CorrelationId → correlation.id on every OTel log record
    .WithEnvironment("MyApp", env) // AppName, Environment, MachineName → OTel attributes
    .WithPiiMasking()              // email, phone, card, SSN masked before OTLP write
    .WithUserContext()             // UserId, UserName, UserRole → OTel attributes
    .WriteTo(new ColoredConsoleSink(), LogLevel.Debug)
    .WriteTo(new OtlpLogSink(otlpOptions), LogLevel.Information));

builder.Services.AddSinkSharpDashboard(dashSink);
builder.Services.AddSinkSharpRequestId();
builder.Services.AddSinkSharpRequestPath();
builder.Services.AddSinkSharpElapsedTime();

// Step 3: distributed tracing (optional — independent of OtlpLogSink)
builder.Services.AddSinkSharpTracing(otlpOptions, tracing => tracing
    .AddAspNetCoreInstrumentation(o => o.RecordException = true)
    .AddHttpClientInstrumentation()
    .AddOtlpExporter(o =>
    {
        o.Endpoint = otlpOptions.Endpoint;
        o.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.Grpc;
    }));
```

## Supported backends

The same `OtlpLogSinkOptions` works with every backend. Switch backends by changing the endpoint and optionally adding an API key header — no other code changes required.

| Backend | Endpoint | Protocol | Header |
|---|---|---|---|
| Jaeger all-in-one | `http://jaeger:4318` | HttpProtobuf | — |
| Grafana Loki (via Collector) | `http://otel-collector:4317` | Grpc | — |
| Datadog Agent | `http://datadog-agent:4317` | Grpc | — |
| Datadog OTLP intake | `https://http-intake.logs.datadoghq.com/api/v2/logs` | HttpProtobuf | `DD-API-KEY` |
| New Relic | `https://otlp.nr-data.net:4317` | Grpc | `api-key` |
| Honeycomb | `https://api.honeycomb.io` | HttpProtobuf | `x-honeycomb-team` |
| Azure Monitor | via OTel Collector | Grpc | — |
| Any OTel Collector | `http://otelcol:4317` or `:4318` | Grpc or HttpProtobuf | — |

## OtlpLogSinkOptions

```csharp
new OtlpLogSinkOptions
{
    Endpoint              = new Uri("http://localhost:4317"),
    Protocol              = OtlpProtocol.Grpc,       // or OtlpProtocol.HttpProtobuf
    ServiceName           = "MyApp",
    ServiceVersion        = "1.0.0",
    DeploymentEnvironment = "production",
    Headers               = new() { ["DD-API-KEY"] = config["Datadog:ApiKey"] },
    BatchSize             = 512,                      // flush when batch fills
    FlushInterval         = TimeSpan.FromSeconds(5),  // background timer flush
    ExportTimeout         = TimeSpan.FromSeconds(10),
    RetryCount            = 3,                        // exponential back-off: 1s → 2s → 4s
}
```

## LogEvent → OTel LogRecord mapping

Every SinkSharp `LogEvent` maps to an OTel `LogRecord` per the [OTel Log Data Model specification](https://opentelemetry.io/docs/specs/otel/logs/data-model/).

| SinkSharp field | OTel LogRecord field |
|---|---|
| `Timestamp` | `TimeUnixNano` |
| `Level` | `SeverityNumber` + `SeverityText` |
| `RenderedMessage` | `Body` |
| `MessageTemplate` | `Attributes["log.record.original"]` |
| `Category` | `Attributes["code.namespace"]` |
| `CorrelationId` | `Attributes["correlation.id"]` |
| `Properties["AppName"]` etc. | `Attributes` (all enricher values) |
| `Exception.GetType()` | `Attributes["exception.type"]` |
| `Exception.Message` | `Attributes["exception.message"]` |
| `Exception.ToString()` | `Attributes["exception.stacktrace"]` |
| `Activity.Current.TraceId` | `Attributes["trace.id"]` |
| `Activity.Current.SpanId` | `Attributes["span.id"]` |

## OtlpLogSink vs AddSinkSharpTracing

These two are independent. Use one or both depending on your needs.

| | `OtlpLogSink` | `AddSinkSharpTracing` |
|---|---|---|
| What it sends | Log messages | HTTP request spans |
| Port | 4318 HTTP or 4317 gRPC | 4317 gRPC |
| Loki | ✅ All log lines with structured metadata | — |
| Jaeger trace list | — | ✅ All HTTP request spans |
| Jaeger Logs tab | — | ✅ Span events via `Activity.AddEvent()` |
| PII masking | ✅ Before OTLP write | ✅ In span event tags |
| Required for Loki | ✅ | ❌ Not needed |
| Required for Jaeger traces | ❌ Not needed | ✅ |

## Docker Compose — Grafana + Loki + Jaeger

```powershell
# Full Grafana stack
docker compose --profile grafana up -d
dotnet run --launch-profile Grafana
# Logs:   http://localhost:3000 → Explore → Loki
# Traces: http://localhost:16686

# Jaeger only
docker compose --profile jaeger up -d
dotnet run --launch-profile Jaeger
# Traces: http://localhost:16686
```

See [SinkSharp.OpenTelemetrySample](../../samples/SinkSharp.OpenTelemetrySample) for a complete working sample with all three backends.

## Dependencies

| Package | Version | Purpose |
|---|---|---|
| `SinkSharp.Core` | ≥1.0.11 | LogEvent, ISink, enricher pipeline |
| `OpenTelemetry.Extensions.Hosting` | 1.20.1 | `AddSinkSharpTracing()` registration |

## Release notes

### v1.0.4
- **Improved: distributed-trace correlation now reaches every exported log record.** `trace.id`/`span.id` are now reliably populated on every exported OTLP log record whenever the caller has an active distributed-trace span. `Activity.Current`'s `TraceId`/`SpanId` are captured on the caller thread (in `SinkSharpLogger.BuildEvent`, `SinkSharp.Core` 1.2.1) — the same place and reason `CorrelationId` already was — and carried on the event as `LogEvent.TraceId`/`SpanId`. `OtlpLogRecordBuilder` now reads those directly instead of `Activity.Current`, which is only valid on the thread that started the span.
- `SinkSharp.Sinks.Kafka`'s `KafkaLogSink` received the matching fix in the same release cycle.
- No wire-format or public API change on this package's side — same attribute keys (`trace.id`/`span.id`), now populated consistently.
- Requires `SinkSharp.Core` 1.2.1+.

### v1.0.3
- Internal `ProtoWriter` now builds each Protobuf message in an `ArrayPool<byte>`-rented buffer instead of a `List<byte>` materialized to a throwaway array at every nesting level — fewer allocations per flush, no wire-format or public API change
- Nested messages (`ResourceLogs`/`ScopeLogs`/`LogRecord`/`KeyValue`/`AnyValue`) are embedded by copying the child writer's bytes directly into the parent once; strings are UTF-8-encoded straight into the buffer
- Verified against Grafana Loki: Info and Error severity records both round-trip with correct `severity_number`/`severity_text` and all attributes intact
- 576 tests passing (288 per TFM, net9.0 and net10.0)

### v1.0.1
- Binary Protobuf field numbers aligned with the current opentelemetry-proto spec — verified with Grafana Loki, Jaeger and the OTel Collector
- gRPC over plain `http://` endpoints: HTTP/2 enforced with `EnableMultipleHttp2Connections` and `HttpVersionPolicy.RequestVersionOrHigher`
- Lighter dependency graph: the wire format uses a built-in varint encoder, so `Google.Protobuf` is no longer required
- Verified working with Grafana Loki 3.4.1, Jaeger 1.65.0, OTel Collector 0.164.0

### v1.0.0
- `OtlpLogSink` — ISink that exports to any OTLP backend via binary Protobuf
- `OtlpLogSinkOptions` — unified config for endpoint, protocol, headers, service attributes, batching, retry
- `OtlpProtocol` enum — `Grpc` (port 4317) and `HttpProtobuf` (port 4318)
- `AddSinkSharpTracing()` — distributed tracing registration with configureTracing callback
- `OtlpSuppressingHandler` — prevents instrumentation libraries from tracing the sink's own export calls
- Binary Protobuf wire format implemented from scratch using Google.Protobuf — no third-party proto package
- Verified working with Grafana Loki, Jaeger, and Datadog

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |

