using System.Diagnostics;
using NATS.Client.Core;
using NATS.Client.JetStream;
using SinkSharp.Core;

namespace SinkSharp.Sinks.NATS;

/// <summary>How a <see cref="NatsLogSink"/> publishes each event.</summary>
public enum NatsDeliveryMode
{
    /// <summary>
    /// Core NATS publish — fire-and-forget, fastest, no persistence. If no subscriber is
    /// currently listening on the subject, the message is simply not received by anyone; there
    /// is nothing to replay later.
    /// </summary>
    Core,

    /// <summary>
    /// JetStream publish — persisted to an existing stream and acknowledged by the server before
    /// <see cref="NatsLogSink.EmitAsync"/> returns. The subject must belong to a stream you've
    /// already created; <see cref="NatsLogSink"/> does not create streams itself. Slower than
    /// <see cref="Core"/> (it waits for the ack round-trip) but durable and deduplicated via
    /// <see cref="NatsLogSinkOptions.MessageId"/>.
    /// </summary>
    JetStream,
}

/// <summary>
/// Configuration for <see cref="NatsLogSink"/>.
/// </summary>
public sealed class NatsLogSinkOptions
{
    /// <summary>
    /// Comma-separated list of NATS server URLs, e.g. <c>"nats://server1:4222,nats://server2:4222"</c>.
    /// Required unless <see cref="Connection"/> is supplied.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>
    /// The subject every event from this sink is published to by default, when
    /// <see cref="Subject"/> isn't set. Required unless <see cref="Subject"/> is.
    /// </summary>
    public string? SubjectName { get; init; }

    /// <summary>
    /// Selects the subject for each event. Default <c>null</c>, in which case
    /// <see cref="SubjectName"/> is used for every event. Set this instead of
    /// <see cref="SubjectName"/> if you want events routed to different subjects — e.g. by
    /// category (<c>e => $"logs.{e.Category}"</c>) — the same role
    /// <c>KafkaLogSinkOptions.PartitionKey</c> plays for the Kafka sink, but for subject selection
    /// rather than partition assignment (NATS has no partitions). One of <see cref="SubjectName"/>
    /// or <see cref="Subject"/> is required.
    /// </summary>
    public Func<LogEvent, string>? Subject { get; init; }

    /// <summary>
    /// How this sink publishes each event. Default <see cref="NatsDeliveryMode.Core"/>
    /// (fire-and-forget, fastest). Set to <see cref="NatsDeliveryMode.JetStream"/> for persisted,
    /// acknowledged, deduplicated delivery — the subject must already belong to a JetStream stream
    /// you've created ahead of time.
    /// </summary>
    public NatsDeliveryMode DeliveryMode { get; init; } = NatsDeliveryMode.Core;

    /// <summary>
    /// JetStream deduplication key for each event, sent as the <c>Nats-Msg-Id</c> header. Only
    /// used when <see cref="DeliveryMode"/> is <see cref="NatsDeliveryMode.JetStream"/>. Defaults
    /// to <see cref="LogEvent.EventId"/> (always present and unique per event). A repeat of the
    /// same ID within the stream's configured deduplication window is rejected by the server as a
    /// duplicate rather than stored twice.
    /// </summary>
    public Func<LogEvent, string> MessageId { get; init; } = e => e.EventId;

    /// <summary>
    /// When <c>true</c> (default), stamps the level, category, and event ID as native NATS
    /// message headers alongside the JSON body — so a consumer can filter or route without
    /// deserializing every message first.
    /// </summary>
    public bool IncludeHeaders { get; init; } = true;

    /// <summary>
    /// Caps the total on-wire payload size, in bytes — the JSON body, compared against the
    /// server's configured <c>max_payload</c> (1&#160;MB by default). Default <c>null</c> (no
    /// cap). When set, the same truncate-then-drop-then-shrink behavior as
    /// <c>SinkSharp.Sinks.Kafka</c> applies: the exception text and rendered message are
    /// truncated first, then (if still over budget) the largest structured properties are
    /// dropped, with an <c>@droppedProperties</c> field listing their names, then the exception
    /// text/rendered message are shrunk further — all the way to empty if necessary — rather than
    /// failing the publish outright.
    /// </summary>
    public int? MaxPayloadBytes { get; init; }

    /// <summary>Authentication token. Mutually exclusive with the other auth options below.</summary>
    public string? Token { get; init; }

    /// <summary>Username for username/password authentication.</summary>
    public string? Username { get; init; }

    /// <summary>Password for username/password authentication.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// NKey seed (the private key half of an NKey pair) for NKey-based authentication. Verify the
    /// exact <c>NatsAuthOpts</c> property name against the installed <c>NATS.Client.Core</c>
    /// version when wiring this up — it wasn't confirmed against the real source for this release.
    /// </summary>
    public string? NKeySeed { get; init; }

    /// <summary>
    /// Path to a JWT-based <c>.creds</c> credentials file, for decentralized (operator/account/user
    /// JWT) authentication. Verify the exact <c>NatsAuthOpts</c> property name against the
    /// installed <c>NATS.Client.Core</c> version when wiring this up — it wasn't confirmed against
    /// the real source for this release.
    /// </summary>
    public string? CredentialsFile { get; init; }

    /// <summary>
    /// TLS mode. Default <c>null</c> (the client's own <c>Auto</c> default applies: TLS is
    /// attempted opportunistically for a <c>nats://</c> URL and required for a <c>tls://</c> one).
    /// </summary>
    public TlsMode? TlsMode { get; init; }

    /// <summary>Path to a client certificate file, for a server requiring mutual TLS (mTLS).</summary>
    public string? TlsCertFile { get; init; }

    /// <summary>Path to the client private key file for mTLS. Used with <see cref="TlsCertFile"/>.</summary>
    public string? TlsKeyFile { get; init; }

    /// <summary>Path to a CA certificate file, for a server with a self-signed or private CA.</summary>
    public string? TlsCaFile { get; init; }

    /// <summary>
    /// Identifies this connection to the server (shows up in server-side monitoring) — e.g.
    /// <c>"myapp-prod"</c>. Default <c>null</c> (the client's own default applies).
    /// </summary>
    public string? ConnectionName { get; init; }

    /// <summary>
    /// Extra or overriding <c>NatsOpts</c> settings (e.g. reconnect wait/attempts, flusher
    /// options) not otherwise exposed above. When supplied, <see cref="Url"/>,
    /// <see cref="ConnectionName"/>, and the auth/TLS properties above are applied on top of it.
    /// </summary>
    public NatsOpts? AdditionalConfig { get; init; }

    /// <summary>
    /// Reuse an existing <see cref="NatsConnection"/> instead of letting the sink build and own
    /// one. When supplied, <see cref="Url"/> and the other connection-config properties above are
    /// ignored — configure the supplied connection directly — and the sink never disposes it.
    /// </summary>
    public NatsConnection? Connection { get; init; }

    /// <summary>
    /// How long <c>DisposeAsync</c> waits for in-flight publishes to complete before disposing
    /// the connection. Default 10 seconds. Ignored when <see cref="Connection"/> is supplied.
    /// </summary>
    public TimeSpan FlushTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Optional callback invoked when the underlying connection disconnects. Runs on a client
    /// background thread; keep it fast and non-blocking, same caveats as
    /// <c>KafkaLogSinkOptions.OnError</c>.
    /// </summary>
    public Action? OnDisconnected { get; init; }

    /// <summary>Optional callback invoked when the underlying connection reconnects after a disconnect.</summary>
    public Action? OnReconnected { get; init; }

    /// <summary>
    /// Optional callback for connection-level errors (distinct from a per-publish failure, which
    /// always throws from <see cref="NatsLogSink.EmitAsync"/> instead). Same threading and
    /// exception-handling caveats as <c>KafkaLogSinkOptions.OnError</c> — a throwing callback is
    /// caught and discarded, never propagated.
    /// </summary>
    public Action<Exception>? OnError { get; init; }
}
