# SinkSharp.Sinks.NATS

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.NATS.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.NATS)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

NATS sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9 and .NET 10.

Publishes every log event as JSON to a NATS subject, via the official `NATS.Net` client, with an optional JetStream mode for persisted, acknowledged delivery. Alongside `SinkSharp.Sinks.Kafka`, this is one of two SinkSharp packages with an external dependency — the NATS wire protocol (subject routing, JetStream persistence, auth, TLS) is too large a surface to hand-roll safely.

## NATS, with the options that actually matter for production

- **Typed delivery modes** — pick `Core` (fire-and-forget, fastest) or `JetStream` (persisted, acknowledged, deduplicated) by name, instead of assembling the distinction yourself
- **Fixed subject by default, per-event selector when you need it** — `SubjectName` covers the common single-subject setup; supply `Subject` instead (or alongside) for per-category, per-tenant, or otherwise dynamic routing, with zero extra wiring
- **Trace correlation out of the box** — `trace.id`/`span.id` ride along on every message automatically whenever there's an active distributed trace, the same convention `SinkSharp.Sinks.Kafka` and `SinkSharp.Sinks.OpenTelemetry` use
- **JetStream deduplication** — a configurable message-ID selector (defaults to the event ID) sent as the standard `Nats-Msg-Id` header, so a repeat within the stream's dedup window is rejected by the server instead of stored twice
- **Typed security for every real-world setup** — token, username/password, NKey, and JWT-credentials-file authentication, plus TLS (including mutual TLS), are first-class configuration options, not something you assemble from a generic settings object
- **Two escape hatches, not one** — `AdditionalConfig` for any advanced client setting not yet exposed as a typed option, and a fully bring-your-own, externally-owned connection for complete control when you need it
- **Graceful handling of oversized payloads** — an oversized property is dropped individually with the rest of the message intact, instead of failing the whole log event
- **Works in Native AOT–published apps** — JSON serialization doesn't rely on reflection, so it runs unchanged under full trimming

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.NATS
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new NatsLogSink(new NatsLogSinkOptions
    {
        Url = "nats://localhost:4222",
        SubjectName = "myapp.logs",
    })));
```

Want persisted, acknowledged delivery instead of fire-and-forget? Switch to JetStream mode — the subject must already belong to a stream you've created ahead of time:

```csharp
.WriteTo(new NatsLogSink(new NatsLogSinkOptions
{
    Url = "nats://localhost:4222",
    SubjectName = "myapp.logs",
    DeliveryMode = NatsDeliveryMode.JetStream,
}))
```

## Message format

Same CLEF-like field shape as [SinkSharp.Sinks.File](https://www.nuget.org/packages/SinkSharp.Sinks.File) and [SinkSharp.Sinks.Kafka](https://www.nuget.org/packages/SinkSharp.Sinks.Kafka) — kept consistent so a consumer reading a NATS subject, a Kafka topic, and a JSONL file all see the same event shape:

```json
{"@t":"2026-12-07T15:32:01.234Z","@l":"Information","@mt":"Order {OrderId} placed by {Customer}","@m":"Order 42 placed by alice","@i":"8821","@cat":"MyApp.Orders","OrderId":42,"Customer":"alice","CorrelationId":"abc123"}
```

| Field | Meaning |
|---|---|
| `@t` | Timestamp (ISO 8601 UTC) |
| `@l` | Log level |
| `@mt` | Message template |
| `@m` | Rendered message |
| `@i` | SinkSharp's internal event ID |
| `@cat` | Logger category |
| `@x` / `@xt` | Exception `ToString()` / exception type name (only when an exception is present) |
| `trace.id` / `span.id` | The active distributed trace's trace and span ID, when there is one |
| All other fields | Structured properties stamped by enrichers |

## Subject routing

`SubjectName` is the fixed subject every event publishes to — the usual setup for a single logging subject per application. For per-event routing instead (one subject per category, per tenant, or any other split), supply `Subject`, a selector called for every event; when both are set, `Subject` takes precedence:

```csharp
new NatsLogSinkOptions
{
    Url = "nats://localhost:4222",
    Subject = e => $"myapp.logs.{e.Category}",
}
```

## Delivery modes

- **`NatsDeliveryMode.Core`** (default) — fire-and-forget. Fastest. If no subscriber is currently listening on the subject, the message simply isn't received by anyone; there's nothing to replay later.
- **`NatsDeliveryMode.JetStream`** — persisted to an existing stream and acknowledged by the server before `EmitAsync` returns. Deduplicated via `MessageId` (defaults to the event ID), sent as the standard `Nats-Msg-Id` header — a repeat within the stream's configured dedup window is rejected rather than stored twice. `NatsLogSink` does not create streams itself; the subject must already belong to one you've created ahead of time.

A broker-rejected publish or a failed JetStream ack throws, so the pipeline's own sink-failure handling logs it and increments the failure counter — the same as every other sink. A NATS outage never crashes your app or blocks your other sinks.

## Connecting to a secured server

```csharp
new NatsLogSinkOptions
{
    Url = "nats://localhost:4222",
    SubjectName = "myapp.logs",
    Username = "myapp",
    Password = builder.Configuration["Nats:Password"],
}
```

Token, NKey, and JWT-credentials-file authentication are also first-class options (`Token`, `NKeySeed`, `CredentialsFile`). For a server with a self-signed or private CA, or requiring mutual TLS, set `TlsMode` plus `TlsCaFile`/`TlsCertFile`/`TlsKeyFile`.

Anything else the client supports but isn't exposed directly goes through `AdditionalConfig`:

```csharp
new NatsLogSinkOptions
{
    SubjectName = "myapp.logs",
    AdditionalConfig = new NatsOpts { Url = "nats://localhost:4222" },
}
```

## Oversized messages

NATS servers reject anything over `max_payload` (1 MB by default). Set `MaxPayloadBytes` to cap it instead — the same truncate-then-drop-then-shrink behavior as `SinkSharp.Sinks.Kafka` applies: the exception text and rendered message are truncated first, then the largest structured properties are dropped (recorded in `@droppedProperties`), then the exception text/rendered message are shrunk further if still needed, rather than failing the publish outright.

```csharp
new NatsLogSinkOptions
{
    SubjectName = "myapp.logs",
    MaxPayloadBytes = 1_000_000,
}
```

## Verifying connectivity at startup

```csharp
await using var natsSink = new NatsLogSink(new NatsLogSinkOptions
{
    Url = "nats://localhost:4222",
    SubjectName = "myapp.logs",
});

if (!await natsSink.TestConnectionAsync())
    throw new InvalidOperationException("Could not reach the NATS server — check Url.");
```

## Observing connection-level errors and diagnostics

```csharp
new NatsLogSinkOptions
{
    SubjectName = "myapp.logs",
    OnDisconnected = () => myMetrics.RecordNatsDisconnect(),
    OnReconnected  = () => myMetrics.RecordNatsReconnect(),
    OnError        = ex => myLogger.LogDebug(ex, "NATS connection error"),
}
```

These run on a client-managed background path — keep them fast and non-blocking. A throwing callback is caught and discarded rather than propagating anywhere; SinkSharp never forwards these back through this (or any other) SinkSharp sink automatically, to avoid a recursive logging loop.

## Bring your own connection

Already managing a shared `NatsConnection` elsewhere in your app? Pass it in directly — the sink never disposes a supplied connection, so you stay in control of its lifetime:

```csharp
new NatsLogSinkOptions
{
    SubjectName = "myapp.logs",
    Connection = myExistingConnection,
}
```

## Third-party notices

`SinkSharp.Sinks.NATS` references the official [`NATS.Net`](https://www.nuget.org/packages/NATS.Net) client, licensed under the [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0) — the same license as SinkSharp itself. No source from this or any other dependency is copied into this repository; it's a standard NuGet package reference, pulled in automatically when you install `SinkSharp.Sinks.NATS`. Unlike `SinkSharp.Sinks.Kafka`'s dependency on the natively-implemented `librdkafka`, `NATS.Net` is a fully managed client with no native library of its own, so there's no separate license to track here.

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.2.1 |
| NATS.Net | ≥ 3.3.2 |

## Release notes

### v1.0.1
- Works in Native AOT–published apps
- Output format and oversized-payload handling are unchanged

### v1.0.0
- `NatsLogSink` — publishes log events as JSON (same CLEF-like shape as `SinkSharp.Sinks.File`/`SinkSharp.Sinks.Kafka`) to a NATS subject via `NATS.Net`
- Typed `DeliveryMode`: `Core` (fire-and-forget) or `JetStream` (persisted, acknowledged, deduplicated via `Nats-Msg-Id`)
- Subject selector with the same correlation fallback chain as the Kafka sink
- Native NATS message headers (`level`/`category`/`eventId`) alongside the JSON body, on by default; toggle with `IncludeHeaders`
- Trace-context correlation (`trace.id`/`span.id`), the same convention `SinkSharp.Sinks.Kafka` and `SinkSharp.Sinks.OpenTelemetry` use
- First-class auth properties (`Token`, `Username`/`Password`, `NKeySeed`, `CredentialsFile`) and TLS properties (`TlsMode`, `TlsCertFile`/`TlsKeyFile`/`TlsCaFile`) for secured servers
- `TestConnectionAsync()` to verify connectivity up front instead of discovering a bad config on the first failed publish
- `MaxPayloadBytes` to truncate or drop oversized fields instead of failing the whole publish when a message would exceed the server's `max_payload`
- Bring your own `NatsConnection`, or an `AdditionalConfig` for any client setting not otherwise exposed
- Throws on a rejected or undeliverable message, same as every other sink's failure handling

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
