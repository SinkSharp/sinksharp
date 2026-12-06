# SinkSharp.Sinks.Kafka

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Kafka.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Kafka)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Apache Kafka sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9 and .NET 10.

Publishes every log event as JSON to a Kafka topic, via the official `Confluent.Kafka` client. This is the only SinkSharp package with an external dependency — the Kafka wire protocol (broker metadata discovery, partition assignment, SASL/TLS, compression) is too large a surface to hand-roll safely, so this sink builds on the same client most other .NET Kafka integrations do.

## Kafka, with the options that actually matter for production

- **Typed durability levels** — pick `Strongest`, `LeaderOnly`, or `FireAndForget` by name, instead of memorizing raw acknowledgment values
- **Built-in partition-key strategy** — route by a custom key, or let it fall back automatically to the active correlation ID or trace ID, so related events land on the same partition with zero extra wiring
- **Trace correlation out of the box** — `trace.id`/`span.id` ride along on every message automatically whenever there's an active distributed trace, so your Kafka logs connect straight into the rest of your observability stack
- **Real diagnostic visibility** — `OnError`/`OnLog` hooks surface the producer's actual connection, broker, and delivery lifecycle, not just swallowed exceptions
- **Typed security for every real-world setup** — mTLS, SASL_SSL, and SASL_PLAINTEXT are first-class configuration options, not something you assemble from a generic settings dictionary
- **Two escape hatches, not one** — `AdditionalConfig` for any advanced setting not yet exposed as a typed option, and a fully bring-your-own, externally-owned producer for complete control when you need it
- **Graceful handling of oversized payloads** — an oversized property is dropped individually with the rest of the message intact, instead of failing the whole log event

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Kafka
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new KafkaLogSink(new KafkaLogSinkOptions
    {
        BootstrapServers = "broker1:9092,broker2:9092",
        Topic = "myapp-logs",
    })));
```

Want different topics for different levels or categories? Register a second `KafkaLogSink`, same pattern as any other per-sink minimum level:

```csharp
.WriteTo(new KafkaLogSink(new KafkaLogSinkOptions
{
    BootstrapServers = "broker1:9092,broker2:9092",
    Topic = "myapp-logs-errors",
}), LogLevel.Error)
```

## Message format

Same CLEF-like field shape as [SinkSharp.Sinks.File](https://www.nuget.org/packages/SinkSharp.Sinks.File) — kept consistent so a consumer reading both a Kafka topic and a JSONL file sees the same event shape:

```json
{"@t":"2026-10-27T15:32:01.234Z","@l":"Information","@mt":"Order {OrderId} placed by {Customer}","@m":"Order 42 placed by alice","@i":"8821","@cat":"MyApp.Orders","OrderId":42,"Customer":"alice","CorrelationId":"abc123"}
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
| `trace.id` / `span.id` | The active `Activity`'s trace and span ID, when there is one — links the event back to the distributed trace it happened during |
| All other fields | Structured properties stamped by enrichers |

## Partitioning

The default partition key falls back through three sources, in order:

1. `CorrelationId` — every event for one logical request/operation lands on the same partition, preserving per-request ordering for a consumer.
2. The active `Activity`'s trace ID, if one's running and `CorrelationId` isn't set — the same convention used for the `trace.id` field in the message body, so events sharing a distributed trace still land together even without an explicit correlation ID.
3. `EventId` — always present, so this step never falls through to `null`. Each event at least gets a stable, unique key instead of scattering via Kafka's null-key partitioner.

Override it with a custom selector:

```csharp
new KafkaLogSinkOptions
{
    BootstrapServers = "broker1:9092,broker2:9092",
    Topic = "myapp-logs",
    PartitionKey = e => e.Category,   // partition by logger category instead
}
```

Return `null` from a custom selector to let Kafka assign a partition itself.

## Delivery, durability, and failure handling

- `Acks` and `EnableIdempotence` both default to their strongest settings (`Acks.All`, `EnableIdempotence = true`) — every in-sync replica confirms the write, and duplicate/out-of-order messages from a broker-side retry are prevented. This is the only combination idempotence supports: Kafka's idempotent producer *requires* `acks=all`, and (unlike some other librdkafka settings) this one isn't silently upgraded for you — setting `Acks` to anything else while `EnableIdempotence` is `true` throws an `ArgumentException` at construction time, with a clear message, rather than letting it fail inside librdkafka later.
- For lower-latency, lower-durability delivery instead: set `EnableIdempotence = false` first, then lower `Acks` to `Acks.Leader` (leader-only confirmation) or `Acks.None` (fire-and-forget — fastest, but `EmitAsync` can't detect a failed write in that mode).
- A broker-rejected or undeliverable message throws `ProduceException<TKey,TValue>` from `EmitAsync`, so the pipeline's own sink-failure handling logs it and increments the failure counter — the same as every other sink. A Kafka outage never crashes your app or blocks your other sinks.

## Connecting to a secured cluster

SASL/SSL — the common case for a managed cluster (Confluent Cloud, Azure Event Hubs, Amazon MSK) — is first-class on the options object, no need to reach for `AdditionalConfig`:

```csharp
new KafkaLogSinkOptions
{
    BootstrapServers = "broker1:9092",
    Topic = "myapp-logs",
    SecurityProtocol = SecurityProtocol.SaslSsl,
    SaslMechanism    = SaslMechanism.Plain,
    SaslUsername     = "myapp",
    SaslPassword     = builder.Configuration["Kafka:Password"],
}
```

For a cluster with a self-signed or private CA, also set `SslCaLocation` to the certificate file's path.

For a cluster requiring mutual TLS (mTLS) client authentication instead of (or alongside) SASL, set `SslCertificateLocation` and `SslKeyLocation` (plus `SslKeyPassword` if the key is encrypted):

```csharp
new KafkaLogSinkOptions
{
    BootstrapServers = "broker1:9092",
    Topic = "myapp-logs",
    SecurityProtocol = SecurityProtocol.Ssl,
    SslCertificateLocation = "/etc/myapp/client.pem",
    SslKeyLocation         = "/etc/myapp/client.key",
}
```

Set `ClientId` to identify this producer in broker-side logs, metrics, and quota enforcement — useful for telling multiple services or instances apart:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    ClientId = "myapp-prod",
}
```

Anything else `librdkafka` supports but isn't exposed directly — batch size, broker-side settings not covered above — goes through `AdditionalConfig`:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    AdditionalConfig = new ProducerConfig
    {
        BootstrapServers = "broker1:9092",
        BatchSize = 32_768,
    },
}
```

When `AdditionalConfig` is supplied, `BootstrapServers`/`Acks`/`CompressionType`/`EnableIdempotence`/`SecurityProtocol`/SASL settings/`MessageTimeout`/`LingerMs`/`ClientId` from the options object are still applied on top of it — set `BootstrapServers` either place, not both, to avoid confusion.

## Batching and throughput

**Throughput characteristic:** within one of SinkSharp's queue stripes, a produce call is awaited to completion — including the broker's delivery acknowledgement under the default `Acks.All` — before the stripe moves on to its next event. Produce calls aren't pipelined across events on the same stripe, so per-stripe throughput is bounded by broker round-trip latency rather than by CPU or serialization cost. If you need higher sustained throughput and can tolerate the reduced durability, set `EnableIdempotence = false` and lower `Acks` to `Leader` or `None`.

`LingerMs` controls how long the producer batches events before sending, trading a little latency for larger, more efficient batches — it defaults to `librdkafka`'s own default of 5ms. Raise it under sustained high volume for more batching, or lower it (even to zero) if individual events need minimal delay:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    LingerMs = TimeSpan.FromMilliseconds(20),
}
```

First-class properties for the rest of librdkafka's batching/timeout knobs, instead of reaching for `AdditionalConfig`:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    BatchSize = 64_000,                           // max bytes per batch (default 1,000,000)
    BatchNumMessages = 1_000,                      // max messages per batch (default 10,000)
    QueueBufferingMaxMessages = 50_000,            // producer-wide queue cap, messages (default 100,000)
    QueueBufferingMaxKbytes = 262_144,              // producer-wide queue cap, KB (default 1,048,576)
    SocketTimeout = TimeSpan.FromSeconds(30),       // default network request timeout (default 60s)
    RequestTimeout = TimeSpan.FromSeconds(15),      // broker ack wait, bounded by MessageTimeout (default 30s)
    CompressionType = CompressionType.Gzip,
    CompressionLevel = 6,                           // codec-specific: 0–9 gzip, 0–12 lz4, 0 only for snappy
}
```

### Allocation: why there's no `ArrayPool` here

`EmitAsync`'s own cost (no network) was measured with `KafkaSinkAllocationBenchmark` in `SinkSharp.Benchmarks` (`--filter *KafkaSink*`), against a no-op producer so every allocated byte is attributable to serialization/header-construction, not I/O:

| Scenario | Allocated |
| --- | --- |
| 0 properties, headers on | 1.28 KB |
| 3 properties, headers on | 1.58 KB |
| With exception | 1.64 KB |
| 3 properties, headers off | 1.24 KB |

`ArrayPool` was evaluated against these numbers and deliberately not adopted — this is a measured engineering decision for the current numbers, not a claim that pooling can never improve this path:

- The measured allocation (1.3–1.6 KB/event) doesn't justify the added complexity at realistic logging volumes — it isn't the hot allocation profile `SinkSharp.Sinks.OpenTelemetry`'s own `ArrayPool` pass was solving.
- A pooled buffer specific to this sink has a real lifetime hazard: `Message.Value`'s `byte[]` is held by `librdkafka` until the broker actually acknowledges delivery (which can be well after `ProduceAsync` returns, especially under retries) — not until `EmitAsync` returns. Returning a rented buffer at the point `EmitAsync` finishes, rather than from a delivery-confirmation callback, would hand that same memory to a concurrent caller while Kafka could still be reading it.
- Revisit only if a future benchmark shows this allocation is actually a bottleneck at the volumes you're running — e.g. sustained high-throughput logging where GC pressure from this path specifically shows up in profiling, not just as a theoretical MiB/sec projection.

**Status: closed.** Re-run on both target frameworks after fixing the benchmark's own warm-up/invocation tuning (see `KafkaBenchmarkConfig`'s XML doc): allocation was identical across runtimes (as expected — same IL, same object graph), confirming the table above. .NET 10 showed ~24–26% lower mean execution time than .NET 9 on the same machine in this comparison; take that as one observed data point, not a guaranteed upgrade dividend — it was a single run per runtime, not a repeated cross-runtime trial. Neither number is a Kafka delivery-throughput claim; both measure only this sink's local processing cost against a no-op producer. Next investigation should only reopen this if profiling or real-world usage identifies an actual bottleneck here — the benchmark stays in the suite as a regression baseline in the meantime.

## Delivery timeout

`MessageTimeout` (default 30 seconds, matching `librdkafka`'s own default) bounds how long a produce attempt keeps retrying internally before giving up and failing. Lower it if you'd rather `EmitAsync` fail fast against an unreachable broker than retry silently in the background for the full default window:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    MessageTimeout = TimeSpan.FromSeconds(5),
}
```

## Message headers

By default, every message carries `level`, `category`, and (when present) `eventId` as native Kafka headers alongside the JSON body — so a consumer can filter or route (a Kafka Streams topology, or a plain consumer-side predicate) without deserializing every message first. Turn this off with `IncludeHeaders = false` if you don't need it:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    IncludeHeaders = false,
}
```

## Oversized messages

Kafka brokers reject anything over `message.max.bytes` (1 MB by default). A log event with a huge exception stack trace or a large structured property can hit that limit and throw `ProduceException<TKey,TValue>`. Set `MaxMessageBytes` to cap it instead:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    MaxMessageBytes = 1_000_000,   // match your cluster's actual message.max.bytes directly
}
```

`MaxMessageBytes` caps the *whole* on-wire message — the JSON value plus the partition key and headers, the same total `message.max.bytes` counts against — not just the JSON value in isolation. The sink measures the key and header sizes first and subtracts them from the budget before applying it; set this to your cluster's actual `message.max.bytes` (or a little under it, for any broker-side protocol overhead this doesn't model) rather than manually reserving headroom for the key/headers yourself.

When a message is over budget, the sink truncates the exception text and rendered message first (to a generous 500/200-character starting point); if it's still too big (almost always one oversized structured property), it drops the largest properties, largest first, until it fits — recording which ones in an `@droppedProperties` field rather than silently losing them without a trace. If a budget is tight enough that those two steps alone still aren't enough — a sizeable partition key or headers leaving very little room, combined with an event that has no structured properties left to drop — the sink keeps shrinking the exception text and rendered message further, all the way to empty if necessary, rather than giving up at the 500/200-character starting point and producing something still over budget. The only case this can't fully resolve is a `MaxMessageBytes` smaller than the handful of always-present fields (timestamp, level, category, event ID) plus your key and headers — there, the sink still sends the smallest message it can produce rather than failing the produce outright, but that message may remain slightly over budget.

## Verifying connectivity at startup

A bad `BootstrapServers` value, or a broker you can't reach, otherwise only shows up the first time something actually tries to log — and by then it's deep in a background queue. Check it up front instead:

```csharp
await using var kafkaSink = new KafkaLogSink(new KafkaLogSinkOptions
{
    BootstrapServers = "broker1:9092,broker2:9092",
    Topic = "myapp-logs",
});

if (!await kafkaSink.TestConnectionAsync())
    throw new InvalidOperationException("Could not reach the Kafka cluster — check BootstrapServers.");
```

This fetches broker metadata through a small transient admin client (not the sink's own producer), so it's safe to call regardless of whether the sink owns its producer or one was supplied via `Producer`.

## Observing producer-level errors and diagnostics

`TestConnectionAsync` and a failed `EmitAsync` cover most of what you need, but `librdkafka` also raises things on its own background threads, independent of any single produce call — a connection dropping, all brokers becoming unreachable, a fatal client-level failure. Without a hook into that, those are invisible until the symptom shows up on the next `EmitAsync`. `OnError` and `OnLog` plug into `librdkafka`'s own callbacks for this:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    OnError = error =>
    {
        if (error.IsFatal)
        {
            // The producer itself is no longer usable — recreate the sink, don't just log and continue.
        }
        myMetrics.RecordKafkaError(error.Code, error.IsBrokerError);
    },
    OnLog = log => myLogger.LogDebug("[librdkafka/{Facility}] {Message}", log.Facility, log.Message),
}
```

A few things worth knowing before you set either:

- **Both run on a `librdkafka`-managed thread** — not a thread-pool thread, not SinkSharp's own pipeline thread. Keep them fast and non-blocking; no I/O, no locks that could contend with the hot path.
- **A throwing callback is caught and discarded**, not let through to `librdkafka`'s native callback boundary (an unhandled managed exception crossing that boundary can crash the process). That also means a bug in your callback fails silently rather than surfacing anywhere — test it on its own rather than relying on this path to catch it.
- **SinkSharp never forwards these back through this same `KafkaLogSink`** (or any other SinkSharp sink) automatically, to avoid a recursive logging loop. Route them to wherever you actually want them — your metrics system, a different sink, plain `Console.Error` — from inside the callback.
- **Setting `OnLog` replaces `librdkafka`'s default log handler**, which otherwise writes to stderr — once you set it, those messages only go wherever your callback sends them.
- **Both are ignored when you supply `Producer`** — they're builder callbacks, only registrable before a producer is built, and a supplied producer already is. Register your own on that producer's `ProducerBuilder` before calling `Build()` instead.

## Bring your own producer

Already managing a shared `IProducer<string?, byte[]>` elsewhere in your app (e.g. via a DI-registered Kafka client factory)? Pass it in directly — the sink never flushes or disposes a supplied producer, so you stay in control of its lifetime:

```csharp
new KafkaLogSinkOptions
{
    Topic = "myapp-logs",
    Producer = myExistingProducer,
}
```

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.2.1 |
| Confluent.Kafka | ≥ 2.16.0 |

## Third-party notices

`SinkSharp.Sinks.Kafka` references the official [`Confluent.Kafka`](https://www.nuget.org/packages/Confluent.Kafka) client, licensed under the [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0). No source from this or any other dependency is copied into this repository — it's a standard NuGet package reference, pulled in automatically when you install `SinkSharp.Sinks.Kafka`.

`Confluent.Kafka` in turn depends on `librdkafka` (via `librdkafka.redist`), the native C library it wraps, licensed under a [2-clause BSD license](https://github.com/confluentinc/librdkafka/blob/master/LICENSES.txt) (Copyright 2012, Magnus Edenhill). `librdkafka` itself bundles a small number of independently-licensed components (LZ4, MurmurHash2, snappy-c, tinycthread, and a few others) under their own permissive licenses (BSD, MIT, zlib) — see librdkafka's own `LICENSES.txt` linked above for the full list.

## Release notes

### v1.0.0
- `KafkaLogSink` — publishes log events as JSON (same CLEF-like shape as `SinkSharp.Sinks.File`) to a Kafka topic via `Confluent.Kafka`
- Configurable `Acks`, `CompressionType`, `EnableIdempotence` (on by default); per-event partition key defaults to `CorrelationId`
- First-class SASL/SSL properties (`SecurityProtocol`, `SaslMechanism`, `SaslUsername`, `SaslPassword`, `SslCaLocation`) for connecting to a secured cluster without reaching for `AdditionalConfig`
- Native Kafka message headers (`level`/`category`/`eventId`) alongside the JSON body, on by default — toggle with `IncludeHeaders`
- Configurable `MessageTimeout` bounding how long a produce attempt retries before failing
- Trace-context correlation (`trace.id`/`span.id` from the active `Activity`), the same convention `SinkSharp.Sinks.OpenTelemetry` uses
- `TestConnectionAsync()` to verify cluster connectivity up front instead of discovering a bad config on the first failed produce
- `MaxMessageBytes` to truncate or drop oversized fields instead of failing the whole produce when a message would exceed the broker's `message.max.bytes`
- Bring your own `IProducer`, or an `AdditionalConfig` for any `librdkafka` setting not otherwise exposed
- Throws on a broker-rejected or undeliverable message, same as every other sink's failure handling

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
