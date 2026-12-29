using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.Kafka;

/// <summary>
/// SinkSharp sink that publishes log events as JSON to an Apache Kafka topic, via the official
/// <c>Confluent.Kafka</c> client.
///
/// <para>
/// Unlike every other SinkSharp sink, this one takes on a real external dependency
/// (<c>Confluent.Kafka</c>, which wraps the native <c>librdkafka</c> library) rather than a
/// hand-rolled implementation. The Kafka wire protocol — broker metadata discovery, partition
/// assignment, SASL/TLS, compression — is too large a surface to safely reimplement for a
/// logging sink; <c>Confluent.Kafka</c> is the same client most other .NET Kafka integrations uses
/// Kafka sink, are built on.
/// </para>
///
/// <para>
/// Each event is serialized with the same CLEF-like field shape <c>RollingFileSink</c> uses
/// (<c>@t</c>/<c>@l</c>/<c>@mt</c>/<c>@m</c>/<c>@i</c>/<c>@cat</c>/<c>@x</c>/<c>@xt</c> plus
/// structured properties) — kept consistent so a consumer reading both a Kafka topic and a
/// JSONL file sees the same event shape. When there's an active <see cref="Activity"/>, its
/// trace and span IDs are included too, the same way <c>SinkSharp.Sinks.OpenTelemetry</c>'s
/// <c>OtlpLogRecordBuilder</c> does, so a Kafka-shipped log can be linked back to the
/// distributed trace it happened during.
/// </para>
///
/// <para>
/// <b>Throughput characteristic:</b> within one of SinkSharp's queue stripes, this sink's
/// <c>ProduceAsync</c> call is awaited to completion (including the broker's delivery
/// acknowledgement under <see cref="Acks.All"/>) before the stripe moves to
/// its next event — produce calls are not pipelined across events on the same stripe. With the
/// default <see cref="Acks.All"/>, per-stripe throughput is therefore bounded by broker round-trip
/// latency, not by CPU or serialization cost. If you need higher sustained throughput and can
/// tolerate the reduced durability, set <see cref="KafkaLogSinkOptions.EnableIdempotence"/> to
/// <c>false</c> and lower <see cref="KafkaLogSinkOptions.Acks"/> to <see cref="Acks.Leader"/> or
/// <see cref="Acks.None"/>.
/// </para>
///
/// <code>
/// builder.Services.AddSinkSharp(options => options
///     .WriteTo(new ColoredConsoleSink())
///     .WriteTo(new KafkaLogSink(new KafkaLogSinkOptions
///     {
///         BootstrapServers = "broker1:9092,broker2:9092",
///         Topic = "myapp-logs",
///     })));
/// </code>
/// </summary>
public sealed class KafkaLogSink : ISink, IAsyncDisposable
{

    private readonly KafkaLogSinkOptions _options;
    private readonly IProducer<string?, byte[]> _producer;
    private readonly bool _ownsProducer;

    /// <inheritdoc/>
    public string Name => "Kafka";

    /// <summary>
    /// <c>false</c> — a produce call already handed to <c>librdkafka</c> (inside
    /// <see cref="EmitAsync"/>'s call to <c>ProduceAsync</c>) keeps sending to the broker
    /// regardless of whether the awaiting .NET code gives up on it. If
    /// <see cref="SinkSharp.Core.Pipeline.LogPipeline"/> cancels an in-flight
    /// <see cref="EmitAsync"/> call during shutdown (see
    /// <see cref="SinkSharp.Core.Queue.AsyncLogQueue.DrainAndStopAsync"/>), the message may
    /// already have been sent — retrying would then risk producing it twice. See the long
    /// remarks on <see cref="ISink.SupportsSafeShutdownRetry"/> for the general explanation.
    /// </summary>
    public bool SupportsSafeShutdownRetry => false;

    /// <summary>Creates a <see cref="KafkaLogSink"/> with the given <paramref name="options"/>.</summary>
    public KafkaLogSink(KafkaLogSinkOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.Topic))
            throw new ArgumentException("Topic is required.", nameof(options));

        if (options.Producer is { } supplied)
        {
            _producer = supplied;
            _ownsProducer = false;
            return;
        }

        if (string.IsNullOrWhiteSpace(options.BootstrapServers))
            throw new ArgumentException(
                "BootstrapServers is required unless Producer is supplied.", nameof(options));

        // Kafka's idempotent producer requires acks=all. librdkafka does NOT silently upgrade
        // Acks when it's been explicitly set to something else — it fails producer construction
        // instead, with a less actionable error. Catch it here first, with a clearer message.
        // Only relevant when we're building the producer ourselves — a supplied Producer owns
        // its own config, which we never touch.
        if (options.EnableIdempotence && options.Acks != Acks.All)
            throw new ArgumentException(
                $"EnableIdempotence requires Acks.All, but Acks is set to {options.Acks}. " +
                "Either leave Acks at its default (All), or set EnableIdempotence = false first.",
                nameof(options));

        var config = options.AdditionalConfig ?? new ProducerConfig();
        config.BootstrapServers  = options.BootstrapServers;
        config.Acks              = options.Acks;
        config.CompressionType   = options.CompressionType;
        config.EnableIdempotence = options.EnableIdempotence;
        config.SecurityProtocol  = options.SecurityProtocol;
        config.MessageTimeoutMs  = (int)options.MessageTimeout.TotalMilliseconds;

        if (options.SecurityProtocol is SecurityProtocol.SaslPlaintext or SecurityProtocol.SaslSsl)
        {
            config.SaslMechanism = options.SaslMechanism;
            config.SaslUsername  = options.SaslUsername;
            config.SaslPassword  = options.SaslPassword;
        }

        if (!string.IsNullOrWhiteSpace(options.SslCaLocation))
            config.SslCaLocation = options.SslCaLocation;

        if (!string.IsNullOrWhiteSpace(options.SslCertificateLocation))
            config.SslCertificateLocation = options.SslCertificateLocation;

        if (!string.IsNullOrWhiteSpace(options.SslKeyLocation))
            config.SslKeyLocation = options.SslKeyLocation;

        if (!string.IsNullOrWhiteSpace(options.SslKeyPassword))
            config.SslKeyPassword = options.SslKeyPassword;

        if (!string.IsNullOrWhiteSpace(options.ClientId))
            config.ClientId = options.ClientId;

        if (options.LingerMs is { } lingerMs)
            config.LingerMs = lingerMs.TotalMilliseconds;

        if (options.BatchSize is { } batchSize)
            config.BatchSize = batchSize;

        if (options.BatchNumMessages is { } batchNumMessages)
            config.BatchNumMessages = batchNumMessages;

        if (options.QueueBufferingMaxMessages is { } queueBufferingMaxMessages)
            config.QueueBufferingMaxMessages = queueBufferingMaxMessages;

        if (options.QueueBufferingMaxKbytes is { } queueBufferingMaxKbytes)
            config.QueueBufferingMaxKbytes = queueBufferingMaxKbytes;

        if (options.SocketTimeout is { } socketTimeout)
            config.SocketTimeoutMs = (int)socketTimeout.TotalMilliseconds;

        if (options.RequestTimeout is { } requestTimeout)
            config.RequestTimeoutMs = (int)requestTimeout.TotalMilliseconds;

        if (options.CompressionLevel is { } compressionLevel)
            config.CompressionLevel = compressionLevel;

        var builder = new ProducerBuilder<string?, byte[]>(config);

        // Both callbacks run on a librdkafka-managed thread. A throwing callback is caught and
        // discarded here, not let through to librdkafka's native callback marshaling — an
        // unhandled managed exception crossing that boundary can crash the process outright.
        if (options.OnError is { } onError)
            builder.SetErrorHandler((_, error) => InvokeIgnoringExceptions(onError, error));

        if (options.OnLog is { } onLog)
            builder.SetLogHandler((_, logMessage) => InvokeIgnoringExceptions(onLog, logMessage));

        _producer     = builder.Build();
        _ownsProducer = true;
    }

    // Deliberately swallows every exception: OnError/OnLog callbacks run on a librdkafka-managed
    // thread, and a throwing callback must not destabilize the producer or interrupt message
    // delivery. This is also deliberately the only thing done with the exception — no logging,
    // no re-throw — to avoid introducing a new logging abstraction or a recursive path back
    // through this (or any other) SinkSharp sink. A misbehaving callback fails silently; test it
    // independently of this sink rather than relying on this path to surface a bug in it.
    private static void InvokeIgnoringExceptions<T>(Action<T> callback, T arg)
    {
        try
        {
            callback(arg);
        }
        catch
        {
            // Intentionally empty — see remarks above.
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Throws <see cref="ProduceException{TKey,TValue}"/> when the broker rejects the write or it
    /// can't be delivered, so the pipeline's own sink-failure handling logs it and increments the
    /// failure counter — the same as every other sink. With <see cref="KafkaLogSinkOptions.Acks"/>
    /// set to <see cref="Acks.None"/> there is no delivery confirmation to fail on, so a dropped
    /// message in that mode is silent, same as any fire-and-forget Kafka producer.
    /// </remarks>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var key     = _options.PartitionKey(logEvent);
        var headers = _options.IncludeHeaders ? BuildHeaders(logEvent) : null;
        var value   = Serialize(logEvent, EffectiveMaxValueBytes(_options.MaxMessageBytes, key, headers));

        await _producer.ProduceAsync(
            _options.Topic,
            new Message<string?, byte[]> { Key = key, Value = value, Headers = headers },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Blocks until every in-flight produce request is acknowledged or <paramref name="ct"/> fires.</remarks>
    public ValueTask FlushAsync(CancellationToken ct = default)
    {
        _producer.Flush(ct);
        return ValueTask.CompletedTask;
    }

    private int _disposed;

    /// <inheritdoc/>
    /// <remarks>Safe to call more than once — only the first call flushes/disposes an owned producer.</remarks>
    public ValueTask DisposeAsync()
    {
        if (_ownsProducer && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _producer.Flush(_options.FlushTimeout);
            _producer.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Verifies connectivity to the cluster by fetching broker metadata, so a misconfigured
    /// <see cref="KafkaLogSinkOptions.BootstrapServers"/> (or an unreachable broker) surfaces
    /// immediately — e.g. at app startup — instead of only showing up later on the first failed
    /// produce call. Uses a small transient <see cref="IAdminClient"/>, not the sink's own
    /// producer, so it's safe to call whether or not this sink owns its producer.
    /// </summary>
    /// <param name="timeout">How long to wait for broker metadata. Default 10 seconds.</param>
    /// <param name="ct">Cancels the check before <paramref name="timeout"/> elapses.</param>
    /// <returns><c>true</c> if the cluster responded; <c>false</c> on any Kafka-level failure (unreachable, auth rejected, etc).</returns>
    public Task<bool> TestConnectionAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_options.BootstrapServers))
            return Task.FromResult(_options.Producer is not null);

        var bootstrapServers = _options.BootstrapServers;
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);

        return Task.Run(() =>
        {
            try
            {
                using var admin = new AdminClientBuilder(new AdminClientConfig
                {
                    BootstrapServers = bootstrapServers,
                    SecurityProtocol = _options.SecurityProtocol,
                    SaslMechanism    = _options.SecurityProtocol is SecurityProtocol.SaslPlaintext or SecurityProtocol.SaslSsl
                        ? _options.SaslMechanism
                        : null,
                    SaslUsername     = _options.SaslUsername,
                    SaslPassword     = _options.SaslPassword,
                    SslCaLocation    = _options.SslCaLocation,
                }).Build();

                admin.GetMetadata(effectiveTimeout);
                return true;
            }
            catch (KafkaException)
            {
                return false;
            }
        }, ct);
    }

    // MaxMessageBytes is a budget for the whole on-wire message, but only the JSON value was being
    // measured against it — the partition key and headers (both real bytes the broker's own
    // message.max.bytes counts) weren't. Subtracting their size from the budget before handing it
    // to Serialize means the *value* truncation/property-dropping in ShrinkToFit actually keeps the
    // whole message under the configured limit, not just the value payload in isolation.
    private static int? EffectiveMaxValueBytes(int? maxMessageBytes, string? key, Headers? headers)
    {
        if (maxMessageBytes is not { } max) return null;

        var overhead = key is null ? 0 : Encoding.UTF8.GetByteCount(key);
        if (headers is not null)
        {
            foreach (var header in headers)
                overhead += Encoding.UTF8.GetByteCount(header.Key) + header.GetValueBytes().Length;
        }

        // Never negative — if the key/headers alone already exceed the budget, there's nothing left
        // for Serialize to work with, so it gets 0 and drops everything droppable rather than being
        // handed a negative number and either throwing or silently not shrinking at all.
        return Math.Max(0, max - overhead);
    }

    private static Headers BuildHeaders(LogEvent e)
    {
        var headers = new Headers
        {
            { "level", Encoding.UTF8.GetBytes(e.Level.ToString()) },
            { "category", Encoding.UTF8.GetBytes(e.Category ?? string.Empty) },
        };

        // Boxed to object? first so this works whichever underlying type EventId is declared as.
        object? eventId = e.EventId;
        if (eventId is not null)
            headers.Add("eventId", Encoding.UTF8.GetBytes(eventId.ToString() ?? string.Empty));

        return headers;
    }

    private static byte[] Serialize(LogEvent e, int? maxMessageBytes)
    {
        var obj = new Dictionary<string, object?>(e.Properties.Count + 8)
        {
            ["@t"]   = e.Timestamp.ToString("O"),
            ["@l"]   = e.Level.ToString(),
            ["@mt"]  = e.MessageTemplate,
            ["@m"]   = e.RenderedMessage,
            ["@i"]   = e.EventId,
            ["@cat"] = e.Category,
        };

        if (e.Exception is not null)
        {
            obj["@x"]  = e.Exception.ToString();
            obj["@xt"] = e.Exception.GetType().FullName;
        }

        // Links this event back to the active distributed trace, same convention
        // SinkSharp.Sinks.OpenTelemetry's OtlpLogRecordBuilder uses.
        //
        // (2026-12-04) This used to read Activity.Current directly, right here, at emit time.
        // That's wrong: EmitAsync runs on the background drainer thread, by which point the
        // caller's `using (activitySource.StartActivity(...))` scope has already disposed —
        // Activity.Current is AsyncLocal-backed and does not survive that hop. The read never
        // threw and never logged anything, it just silently saw null and omitted trace.id/
        // span.id from every message, regardless of whether the caller had an active Activity.
        // A real multi-run consumer dump (events 5/6/7, correlation events, etc.) never showed
        // the fields because of this. Activity.Current is now captured on the CALLER thread
        // instead, in SinkSharpLogger.BuildEvent — the same place and same reason CorrelationId
        // is — and carried on the event as e.TraceId/e.SpanId (backed by Properties["trace.id"]/
        // ["span.id"]), which the foreach below picks up like any other property. Nothing to do
        // here anymore but let that happen.

        foreach (var (k, v) in e.Properties)
            obj[k] = v;

        var bytes = SerializeDictToJson(obj);
        return maxMessageBytes is { } max && bytes.Length > max
            ? ShrinkToFit(obj, bytes, max)
            : bytes;
    }

    // Trims the highest-volume optional fields first — the full exception stack trace, then the
    // rendered message — re-measuring after each cut. If it's still over budget (almost always an
    // oversized structured property), drops the largest properties, largest first, until it fits,
    // and records which ones were dropped rather than silently losing them without a trace.
    //
    // The 500/200-char caps below are a *starting point*, not a hard floor: they keep most of the
    // exception/message readable whenever there's room to spare. But when `max` is small relative
    // to the key/header overhead already subtracted out by the caller (EffectiveMaxValueBytes), or
    // there are no structured properties left to drop, those fixed caps alone can still leave the
    // object over budget — which used to mean ShrinkToFit just gave up and returned an oversized
    // result, silently breaking the "truncate/drop rather than fail the produce outright" guarantee
    // for tight budgets. The final pass below keeps shrinking @x/@m — all the way to empty if truly
    // necessary — until the object fits or there's nothing left to cut.
    private static byte[] ShrinkToFit(Dictionary<string, object?> obj, byte[] bytes, int max)
    {
        var originalX = obj.TryGetValue("@x", out var xVal0) && xVal0 is string x0 ? x0 : null;
        var originalM = obj.TryGetValue("@m", out var mVal0) && mVal0 is string m0 ? m0 : null;

        if (originalX is { Length: > 500 })
        {
            obj["@x"] = Truncate(originalX, 500);
            bytes = SerializeDictToJson(obj);
            if (bytes.Length <= max) return bytes;
        }

        if (originalM is { Length: > 200 })
        {
            obj["@m"] = Truncate(originalM, 200);
            bytes = SerializeDictToJson(obj);
            if (bytes.Length <= max) return bytes;
        }

        var reservedKeys = new HashSet<string> { "@t", "@l", "@mt", "@m", "@i", "@cat", "@x", "@xt", "trace.id", "span.id" };
        var droppableBySize = obj.Keys
            .Where(k => !reservedKeys.Contains(k))
            .Select(k => (Key: k, Size: MeasureJsonBytes(obj[k])))
            .OrderByDescending(p => p.Size)
            .ToList();

        var dropped = new List<string>();
        foreach (var (key, _) in droppableBySize)
        {
            obj.Remove(key);
            dropped.Add(key);
            bytes = SerializeDictToJson(obj);
            if (bytes.Length <= max) break;
        }

        if (dropped.Count > 0)
        {
            obj["@droppedProperties"] = dropped;
            bytes = SerializeDictToJson(obj);
            if (bytes.Length <= max) return bytes;
        }

        // Still over budget with nothing left to drop. Keep shrinking @x, then @m, re-deriving each
        // from the ORIGINAL string (not the already-truncated one) so repeated passes don't stack
        // "…(truncated)" suffixes on top of each other. Cut by at least 32 chars per pass so this
        // always makes progress and terminates; once a field reaches 0 it's set to "" directly
        // (skipping the truncation marker, which would otherwise be the entire remaining content).
        if (originalX is not null || originalM is not null)
        {
            var xLen = originalX is null ? 0 : Math.Min(originalX.Length, 500);
            var mLen = originalM is null ? 0 : Math.Min(originalM.Length, 200);

            while (bytes.Length > max && (xLen > 0 || mLen > 0))
            {
                var overage = bytes.Length - max;
                var step = Math.Max(overage, 32);

                if (xLen > 0)
                {
                    xLen = Math.Max(0, xLen - step);
                    obj["@x"] = xLen == 0 ? string.Empty : Truncate(originalX!, xLen);
                }
                else
                {
                    mLen = Math.Max(0, mLen - step);
                    obj["@m"] = mLen == 0 ? string.Empty : Truncate(originalM!, mLen);
                }

                bytes = SerializeDictToJson(obj);
            }
        }

        // If we're still over budget here, max is smaller than even the minimal envelope (the
        // reserved fields with @x/@m emptied out) — there is nothing left in this message to cut.
        // That's a genuine floor, not a bug: the caller gets the smallest object we could produce.
        return bytes;
    }

    // AOT note: this used to build the Dictionary above and hand it straight to
    // JsonSerializer.SerializeToUtf8Bytes(obj, options). System.Text.Json's reflection-based
    // serializer needs metadata for the RUNTIME type of every boxed value it encounters to resolve
    // a JsonTypeInfo for it — under full trimming / Native AOT that metadata doesn't exist for a
    // type that's only ever boxed into this dictionary at runtime (any user-supplied log property
    // value), since the trimmer can only see declared types, not what ends up boxed in here. That
    // throws System.NotSupportedException ("Serialization and deserialization of 'System.Object'
    // instances is not supported") the first time EmitAsync runs in an AOT-published app — the same
    // failure RollingFileSink had, fixed the same way: write JSON directly with Utf8JsonWriter
    // instead of calling JsonSerializer at all. Every branch below only calls Utf8JsonWriter's own
    // built-in typed Write*/Write*Value overloads, so it's reflection-free and AOT-safe by
    // construction, and each numeric type gets its own case using the writer's native overload for
    // that exact type rather than widening through Convert.ToInt64/ToDouble — a decimal holds up to
    // ~28-29 significant digits vs. double's ~15-17, so widening decimal through double would be a
    // real precision loss for a high-precision value (a logged financial amount, say).
    private static byte[] SerializeDictToJson(Dictionary<string, object?> obj)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            foreach (var (k, v) in obj)
            {
                writer.WritePropertyName(k);
                WriteJsonValue(writer, v);
            }
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    // Measures the JSON byte length of a single arbitrary-typed value, without wrapping it in an
    // object or array — a lone JSON value is valid top-level JSON on its own (RFC 8259), which is
    // exactly what the old JsonSerializer.SerializeToUtf8Bytes(obj[k], options) call measured too.
    private static int MeasureJsonBytes(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            WriteJsonValue(writer, value);
        }
        return buffer.WrittenCount;
    }

    private static void WriteJsonValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:            writer.WriteNullValue(); break;
            case string s:        writer.WriteStringValue(s); break;
            case bool b:          writer.WriteBooleanValue(b); break;
            case byte v8:         writer.WriteNumberValue(v8); break;
            case sbyte v8:        writer.WriteNumberValue(v8); break;
            case short v16:       writer.WriteNumberValue(v16); break;
            case ushort v16:      writer.WriteNumberValue(v16); break;
            case int v32:         writer.WriteNumberValue(v32); break;
            case uint v32:        writer.WriteNumberValue(v32); break;
            case long v64:        writer.WriteNumberValue(v64); break;
            case ulong v64:       writer.WriteNumberValue(v64); break;
            case float vf:        writer.WriteNumberValue(vf); break;
            case double vd:       writer.WriteNumberValue(vd); break;
            case decimal vm:      writer.WriteNumberValue(vm); break;
            case DateTime dt:     writer.WriteStringValue(dt.ToString("O")); break;
            case DateTimeOffset dto: writer.WriteStringValue(dto.ToString("O")); break;
            case TimeSpan ts:     writer.WriteStringValue(ts.ToString()); break;
            case Guid g:          writer.WriteStringValue(g.ToString()); break;
            case Enum en:         writer.WriteStringValue(en.ToString()); break;
            case System.Collections.IEnumerable items:
                writer.WriteStartArray();
                foreach (var item in items)
                    WriteJsonValue(writer, item);
                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(value.ToString());
                break;
        }
    }

    private static string Truncate(string s, int maxChars) =>
        s.Length <= maxChars ? s : s[..maxChars] + "…(truncated)";
}
