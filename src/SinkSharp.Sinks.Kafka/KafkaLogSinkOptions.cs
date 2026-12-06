using System.Diagnostics;
using Confluent.Kafka;
using SinkSharp.Core;

namespace SinkSharp.Sinks.Kafka;

/// <summary>
/// Configuration for <see cref="KafkaLogSink"/>.
/// </summary>
public sealed class KafkaLogSinkOptions
{
    /// <summary>
    /// Comma-separated list of Kafka broker addresses, e.g. <c>"broker1:9092,broker2:9092"</c>.
    /// Required unless <see cref="Producer"/> is supplied.
    /// </summary>
    public string? BootstrapServers { get; init; }

    /// <summary>
    /// The topic every event from this sink is published to. SinkSharp doesn't route events to
    /// different topics by category — register a second <see cref="KafkaLogSink"/> (optionally
    /// with its own per-sink minimum level, same as every other SinkSharp sink) if you need more
    /// than one topic.
    /// </summary>
    public required string Topic { get; init; }

    /// <summary>
    /// Broker acknowledgement level. Default <see cref="Acks.All"/> — every in-sync replica must
    /// confirm the write, the strongest durability guarantee, and the only value compatible with
    /// <see cref="EnableIdempotence"/>'s default of <c>true</c> (Kafka's idempotent producer
    /// requires <c>acks=all</c>; librdkafka fails producer construction if <see cref="Acks"/> is
    /// explicitly set to anything else while idempotence is enabled — see <see cref="EnableIdempotence"/>).
    /// To trade durability for latency instead, set <see cref="EnableIdempotence"/> to <c>false</c>
    /// first, then lower <see cref="Acks"/> to <see cref="Acks.Leader"/> (leader-only confirmation)
    /// or <see cref="Acks.None"/> (fire-and-forget — fastest, but <c>EmitAsync</c> can't detect or
    /// throw on a failed write in that mode).
    /// </summary>
    public Acks Acks { get; init; } = Acks.All;

    /// <summary>Compression applied to the produced batch. Default <see cref="CompressionType.None"/>.</summary>
    public CompressionType CompressionType { get; init; } = CompressionType.None;

    /// <summary>
    /// Enables Kafka's idempotent producer mode, which prevents duplicate or out-of-order
    /// messages on broker-side retries. Default <c>true</c>. Requires <see cref="Acks"/> to be
    /// <see cref="Acks.All"/> — unlike some other librdkafka settings, this one is <em>not</em>
    /// silently upgraded: constructing <see cref="KafkaLogSink"/> throws an
    /// <see cref="ArgumentException"/> if <see cref="Acks"/> is anything other than
    /// <see cref="Acks.All"/> while this is <c>true</c>, rather than letting librdkafka fail with
    /// a less actionable error. Set this to <c>false</c> first if you want a lower <see cref="Acks"/>.
    /// </summary>
    public bool EnableIdempotence { get; init; } = true;

    /// <summary>
    /// Selects the partition key for each event. Default falls back through
    /// <see cref="LogEvent.CorrelationId"/>, then <see cref="LogEvent.TraceId"/> (the trace ID of
    /// whatever <see cref="Activity"/> was active when the event was logged — the same convention
    /// <see cref="KafkaLogSink"/>'s JSON body uses for <c>trace.id</c>), then
    /// <see cref="LogEvent.EventId"/> (always present, so this last step never falls through to
    /// <c>null</c>) — each keeps related events together on one partition (one request, one trace,
    /// or at minimum a stable per-event key) rather than letting events with no correlation at all
    /// scatter via Kafka's null-key partitioner.
    /// </summary>
    public Func<LogEvent, string?> PartitionKey { get; init; } = DefaultPartitionKey;

    private static string? DefaultPartitionKey(LogEvent e)
    {
        if (e.CorrelationId is { } correlationId) return correlationId;

        // (2026-12-04) This used to read Activity.Current directly, here in the sink. That's the
        // same bug Serialize() had: by the time this runs (on the background drainer thread), the
        // caller's Activity has already ended, so Activity.Current was always null here and this
        // branch was silently dead code regardless of whether the caller had an active trace. Use
        // e.TraceId instead — it's captured on the caller thread in SinkSharpLogger.BuildEvent,
        // the only point where Activity.Current is still the one the caller actually set.
        if (e.TraceId is { } traceId) return traceId;

        return e.EventId;
    }

    /// <summary>
    /// Extra or overriding <c>librdkafka</c> configuration (e.g. <c>LingerMs</c>, <c>BatchSize</c>,
    /// SASL/TLS settings for a secured cluster). When supplied, <see cref="BootstrapServers"/>,
    /// <see cref="Acks"/>, <see cref="CompressionType"/>, and <see cref="EnableIdempotence"/> are
    /// applied on top of it — this object is mutated in place, so don't reuse it elsewhere
    /// expecting its original values back.
    /// </summary>
    public ProducerConfig? AdditionalConfig { get; init; }

    /// <summary>
    /// Reuse an existing <see cref="IProducer{TKey,TValue}"/> instead of letting the sink build
    /// and own one. When supplied, <see cref="BootstrapServers"/> and the other producer-config
    /// properties above are ignored — configure the supplied producer directly — and the sink
    /// never flushes or disposes it.
    /// </summary>
    public IProducer<string?, byte[]>? Producer { get; init; }

    /// <summary>
    /// How long <c>DisposeAsync</c> waits for in-flight produce requests to be acknowledged
    /// before disposing the producer. Default 10 seconds. Ignored when <see cref="Producer"/>
    /// is supplied (the sink never owns or flushes a supplied producer).
    /// </summary>
    public TimeSpan FlushTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Security protocol used to connect to the cluster. Default <see cref="Confluent.Kafka.SecurityProtocol.Plaintext"/>.
    /// Set to <see cref="Confluent.Kafka.SecurityProtocol.SaslSsl"/> for most managed clusters
    /// (Confluent Cloud, Azure Event Hubs, Amazon MSK). Ignored when <see cref="Producer"/> is supplied.
    /// </summary>
    public SecurityProtocol SecurityProtocol { get; init; } = SecurityProtocol.Plaintext;

    /// <summary>
    /// SASL mechanism, used when <see cref="SecurityProtocol"/> is <c>SaslPlaintext</c> or <c>SaslSsl</c>.
    /// Default <see cref="Confluent.Kafka.SaslMechanism.Plain"/>.
    /// </summary>
    public SaslMechanism SaslMechanism { get; init; } = SaslMechanism.Plain;

    /// <summary>SASL username. Required when <see cref="SecurityProtocol"/> uses SASL.</summary>
    public string? SaslUsername { get; init; }

    /// <summary>SASL password. Required when <see cref="SecurityProtocol"/> uses SASL.</summary>
    public string? SaslPassword { get; init; }

    /// <summary>
    /// Path to a CA certificate file, for a cluster with a self-signed or private CA. Most managed
    /// clusters use a publicly trusted CA and don't need this set, even with SSL enabled.
    /// </summary>
    public string? SslCaLocation { get; init; }

    /// <summary>
    /// Path to a client certificate file (PEM or PKCS#12), for a cluster that requires mutual TLS
    /// (mTLS) client authentication. Pair with <see cref="SslKeyLocation"/> (and
    /// <see cref="SslKeyPassword"/> if the key is encrypted). Most managed clusters authenticate
    /// via SASL instead and don't need this.
    /// </summary>
    public string? SslCertificateLocation { get; init; }

    /// <summary>Path to the client private key file for mTLS. Used with <see cref="SslCertificateLocation"/>.</summary>
    public string? SslKeyLocation { get; init; }

    /// <summary>Password for an encrypted private key file at <see cref="SslKeyLocation"/>, if any.</summary>
    public string? SslKeyPassword { get; init; }

    /// <summary>
    /// Identifies this producer to the broker (shows up in broker-side logs, metrics, and quota
    /// enforcement) — e.g. <c>"myapp-prod"</c>. Default <c>null</c> (librdkafka's own default,
    /// <c>"rdkafka"</c>, applies). Useful for telling multiple services or instances apart in
    /// broker-side diagnostics.
    /// </summary>
    public string? ClientId { get; init; }

    /// <summary>
    /// How long the producer batches events before sending, to trade a little latency for better
    /// throughput via larger batches. Default <c>null</c> (librdkafka's own default of 5ms applies).
    /// Raise this under sustained high volume for more batching; lower it (e.g. to
    /// <see cref="TimeSpan.Zero"/>) if individual events must reach the broker with minimal delay.
    /// </summary>
    public TimeSpan? LingerMs { get; init; }

    /// <summary>
    /// How long librdkafka keeps retrying a message internally before giving up and failing the
    /// produce. Default 30 seconds (librdkafka's own default). Lower this if you'd rather
    /// <c>EmitAsync</c> fail fast against an unreachable broker instead of retrying silently in
    /// the background for the full default window.
    /// </summary>
    public TimeSpan MessageTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Maximum total size, in bytes, of the messages librdkafka batches into one request — also
    /// capped by <see cref="BatchNumMessages"/> and the broker's <c>message.max.bytes</c>. Default
    /// <c>null</c> (librdkafka's own default of 1,000,000 applies). The first message in a batch is
    /// always included even if it alone exceeds this.
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>
    /// Maximum number of messages librdkafka batches into one request — also capped by
    /// <see cref="BatchSize"/> and the broker's <c>message.max.bytes</c>. Default <c>null</c>
    /// (librdkafka's own default of 10,000 applies).
    /// </summary>
    public int? BatchNumMessages { get; init; }

    /// <summary>
    /// Maximum number of messages allowed on the producer's internal queue, shared across every
    /// topic and partition this producer writes to. Default <c>null</c> (librdkafka's own default
    /// of 100,000 applies). <c>EmitAsync</c> can start blocking (or <c>ProduceAsync</c> throwing
    /// <c>ErrorCode.Local_QueueFull</c>) once this is hit under sustained backpressure from a slow
    /// or unreachable broker.
    /// </summary>
    public int? QueueBufferingMaxMessages { get; init; }

    /// <summary>
    /// Maximum total size, in kilobytes, of messages allowed on the producer's internal queue,
    /// shared across every topic and partition. Default <c>null</c> (librdkafka's own default of
    /// 1,048,576 KB applies). Takes priority over <see cref="QueueBufferingMaxMessages"/> when both
    /// are set.
    /// </summary>
    public int? QueueBufferingMaxKbytes { get; init; }

    /// <summary>
    /// Default network request timeout. For a producer, caps how long a single produce request
    /// waits, bounded by whatever's left of <see cref="MessageTimeout"/> for that message. Default
    /// <c>null</c> (librdkafka's own default of 60 seconds applies).
    /// </summary>
    public TimeSpan? SocketTimeout { get; init; }

    /// <summary>
    /// How long the broker waits for enough replica acknowledgements to satisfy <see cref="Acks"/>
    /// before responding — not how long the client retries overall (that's
    /// <see cref="MessageTimeout"/>). Only meaningful when <see cref="Acks"/> isn't
    /// <see cref="Acks.None"/>. Default <c>null</c> (librdkafka's own default of 30 seconds applies).
    /// </summary>
    public TimeSpan? RequestTimeout { get; init; }

    /// <summary>
    /// Compression level for the codec set by <see cref="CompressionType"/>. Default <c>null</c>
    /// (librdkafka's codec-default level, equivalent to <c>-1</c>, applies). Valid range depends on
    /// the codec: 0–9 for <see cref="Confluent.Kafka.CompressionType.Gzip"/>, 0–12 for
    /// <see cref="Confluent.Kafka.CompressionType.Lz4"/>, only 0 for
    /// <see cref="Confluent.Kafka.CompressionType.Snappy"/>. Ignored when <see cref="CompressionType"/>
    /// is <see cref="Confluent.Kafka.CompressionType.None"/>.
    /// </summary>
    public int? CompressionLevel { get; init; }

    /// <summary>
    /// When <c>true</c> (default), stamps the level, category, and event ID as native Kafka
    /// message headers alongside the JSON body — so a consumer (a Kafka Streams topology, or a
    /// plain consumer-side filter) can route or filter without deserializing every message first.
    /// </summary>
    public bool IncludeHeaders { get; init; } = true;

    /// <summary>
    /// Caps the total on-wire message size, in bytes — the JSON value <em>plus</em> the partition
    /// key and headers, the same total the broker's <c>message.max.bytes</c> (1&#160;MB by default)
    /// counts against. Default <c>null</c> (no cap). A log event with a huge exception stack trace
    /// or a large structured property can hit that limit and throw
    /// <see cref="ProduceException{TKey,TValue}"/>. When set, the key and header sizes are measured
    /// first and subtracted from the budget, then — against whatever's left — the exception text
    /// and rendered message are truncated, then (if still over budget) the largest structured
    /// properties are dropped, with an <c>@droppedProperties</c> field listing their names, rather
    /// than failing the produce outright. Set this to your cluster's actual <c>message.max.bytes</c>
    /// (or a little under it, for any broker-side protocol overhead this doesn't account for) —
    /// you no longer need to manually reserve headroom for the key/headers yourself.
    /// </summary>
    public int? MaxMessageBytes { get; init; }

    /// <summary>
    /// Optional callback for asynchronous producer-level errors — connection failures, all
    /// brokers becoming unreachable, a fatal client-level error — that <c>librdkafka</c> raises
    /// outside the normal produce call path. These can happen between <c>EmitAsync</c> calls (an
    /// idle period with no active produce to fail), so without this they're invisible until the
    /// next produce attempt surfaces a symptom. Default <c>null</c> (no callback; <c>librdkafka</c>'s
    /// own handling applies — generally just logged via <see cref="OnLog"/> or its own default,
    /// not raised anywhere else). Check <see cref="Error.IsFatal"/>: a fatal error means the
    /// producer itself is no longer usable and should be recreated, not just logged.
    ///
    /// <para>
    /// Runs on a <c>librdkafka</c>-managed thread, not a thread pool thread or SinkSharp's own
    /// pipeline thread — keep it fast and non-blocking. If it throws, SinkSharp catches and
    /// discards the exception so a buggy callback can't destabilize the producer or interrupt
    /// message delivery; that also means a throwing callback fails silently rather than
    /// surfacing anywhere, so test it independently of this sink. SinkSharp never forwards these
    /// errors back through this same <see cref="KafkaLogSink"/> (or any other SinkSharp sink)
    /// automatically — route them yourself if you want them logged.
    /// </para>
    ///
    /// <para>
    /// Ignored when <see cref="Producer"/> is supplied — a builder callback can only be
    /// registered before the producer is built, and a supplied producer is already built by the
    /// time it reaches this sink. Register your own error handler on that producer's
    /// <c>ProducerBuilder</c> before calling <c>Build()</c> instead.
    /// </para>
    /// </summary>
    public Action<Error>? OnError { get; init; }

    /// <summary>
    /// Optional callback for <c>librdkafka</c>'s internal diagnostic log messages — connection
    /// state changes, metadata refreshes, broker protocol detail. Default <c>null</c>, in which
    /// case <c>librdkafka</c>'s own default log handler applies (writes to stderr). Setting this
    /// replaces that default — once set, these messages no longer go to stderr on their own;
    /// forward them yourself from inside the callback if you still want that.
    ///
    /// <para>
    /// Same threading and exception-handling caveats as <see cref="OnError"/>: runs on a
    /// <c>librdkafka</c>-managed thread and must not block, and a thrown exception is caught and
    /// discarded by SinkSharp rather than propagating anywhere. SinkSharp never forwards these
    /// log messages back through this same <see cref="KafkaLogSink"/> (or any other SinkSharp
    /// sink) automatically — route them to wherever you want them logged yourself.
    /// </para>
    ///
    /// <para>
    /// Ignored when <see cref="Producer"/> is supplied, for the same reason as
    /// <see cref="OnError"/> — register your own log handler on that producer's
    /// <c>ProducerBuilder</c> before calling <c>Build()</c> instead.
    /// </para>
    /// </summary>
    public Action<LogMessage>? OnLog { get; init; }
}
