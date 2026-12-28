using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.NATS;

/// <summary>
/// SinkSharp sink that publishes log events as JSON to a NATS subject, via the official
/// <c>NATS.Net</c> client, with an optional JetStream mode for persisted/acknowledged delivery.
///
/// <para>
/// Alongside <c>SinkSharp.Sinks.Kafka</c>, this is one of two SinkSharp packages that take on a
/// real external dependency rather than a hand-rolled implementation, for the same reason: the
/// NATS wire protocol (subject routing, JetStream persistence, auth, TLS) is too large a surface
/// to safely reimplement for a logging sink.
/// </para>
///
/// <para>
/// Each event is serialized with the same CLEF-like field shape <c>RollingFileSink</c> and
/// <c>KafkaLogSink</c> use (<c>@t</c>/<c>@l</c>/<c>@mt</c>/<c>@m</c>/<c>@i</c>/<c>@cat</c>/
/// <c>@x</c>/<c>@xt</c> plus structured properties), including <c>trace.id</c>/<c>span.id</c>
/// when there's an active distributed trace — kept consistent so a consumer reading a NATS
/// subject, a Kafka topic, and a JSONL file all see the same event shape.
/// </para>
///
/// <code>
/// builder.Services.AddSinkSharp(options => options
///     .WriteTo(new ColoredConsoleSink())
///     .WriteTo(new NatsLogSink(new NatsLogSinkOptions
///     {
///         Url = "nats://localhost:4222",
///         SubjectName = "myapp.logs",
///     })));
/// </code>
/// </summary>
public sealed class NatsLogSink : ISink, IAsyncDisposable
{

    private readonly NatsLogSinkOptions _options;
    private readonly NatsConnection _connection;
    private readonly INatsJSContext? _jetStream;
    private readonly bool _ownsConnection;

    /// <inheritdoc/>
    public string Name => "NATS";

    /// <summary>
    /// <c>false</c> in <see cref="NatsDeliveryMode.JetStream"/> mode — a publish already handed
    /// to the client may already be durably stored on the server before local .NET cancellation
    /// is observed, so retrying risks a duplicate (mitigated, but not eliminated, by
    /// <see cref="NatsLogSinkOptions.MessageId"/> deduplication). <c>true</c> in
    /// <see cref="NatsDeliveryMode.Core"/> mode — there's no persistence to duplicate, so a
    /// cancelled-and-retried publish is harmless. See the long remarks on
    /// <see cref="ISink.SupportsSafeShutdownRetry"/> for the general explanation.
    /// </summary>
    public bool SupportsSafeShutdownRetry => _options.DeliveryMode == NatsDeliveryMode.Core;

    /// <summary>Creates a <see cref="NatsLogSink"/> with the given <paramref name="options"/>.</summary>
    public NatsLogSink(NatsLogSinkOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));

        if (options.Subject is null && string.IsNullOrWhiteSpace(options.SubjectName))
            throw new ArgumentException("SubjectName or Subject is required.", nameof(options));

        if (options.Connection is { } supplied)
        {
            _connection     = supplied;
            _ownsConnection = false;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(options.Url))
                throw new ArgumentException(
                    "Url is required unless Connection is supplied.", nameof(options));

            var opts = options.AdditionalConfig ?? NatsOpts.Default;
            opts = opts with { Url = options.Url };

            if (!string.IsNullOrWhiteSpace(options.ConnectionName))
                opts = opts with { Name = options.ConnectionName };

            if (options.TlsMode is { } tlsMode)
                opts = opts with { TlsOpts = (opts.TlsOpts ?? new NatsTlsOpts()) with { Mode = tlsMode } };

            if (!string.IsNullOrWhiteSpace(options.TlsCertFile))
                opts = opts with { TlsOpts = (opts.TlsOpts ?? new NatsTlsOpts()) with { CertFile = options.TlsCertFile } };

            if (!string.IsNullOrWhiteSpace(options.TlsKeyFile))
                opts = opts with { TlsOpts = (opts.TlsOpts ?? new NatsTlsOpts()) with { KeyFile = options.TlsKeyFile } };

            if (!string.IsNullOrWhiteSpace(options.TlsCaFile))
                opts = opts with { TlsOpts = (opts.TlsOpts ?? new NatsTlsOpts()) with { CaFile = options.TlsCaFile } };

            // NOTE: Token/Username/Password are wired below against NatsAuthOpts's believed shape.
            // NKeySeed/CredentialsFile property names were NOT confirmed against the real
            // NATS.Client.Core source for this release (the documentation reachable while building
            // this sink didn't cover them) — verify both against the installed package version
            // before relying on NKey or JWT-credentials-file authentication.
            if (options.Token is { } token)
                opts = opts with { AuthOpts = NatsAuthOpts.Default with { Token = token } };
            else if (options.Username is not null || options.Password is not null)
                opts = opts with { AuthOpts = NatsAuthOpts.Default with { Username = options.Username, Password = options.Password } };
            else if (options.NKeySeed is { } nkeySeed)
                opts = opts with { AuthOpts = NatsAuthOpts.Default with { NKey = nkeySeed } };
            else if (options.CredentialsFile is { } credsFile)
                opts = opts with { AuthOpts = NatsAuthOpts.Default with { CredsFile = credsFile } };

            _connection     = new NatsConnection(opts);
            _ownsConnection = true;
        }

        if (options.OnDisconnected is { } onDisconnected)
            _connection.ConnectionDisconnected += (_, _) => { InvokeIgnoringExceptions(onDisconnected); return default; };

        if (options.OnReconnected is { } onReconnected)
            _connection.ConnectionOpened += (_, _) => { InvokeIgnoringExceptions(onReconnected); return default; };

        _jetStream = options.DeliveryMode == NatsDeliveryMode.JetStream
            ? new NatsJSContext(_connection)
            : null;
    }

    // Same swallow-everything rationale as KafkaLogSinkOptions.OnError/OnLog: these run on a
    // client-managed background path, and a throwing callback must not destabilize the
    // connection or interrupt publishing. A misbehaving callback fails silently; test it
    // independently of this sink rather than relying on this path to surface a bug in it.
    private static void InvokeIgnoringExceptions(Action callback)
    {
        try { callback(); }
        catch { /* Intentionally empty — see remarks above. */ }
    }

    private static void InvokeIgnoringExceptions(Action<Exception> callback, Exception ex)
    {
        try { callback(ex); }
        catch { /* Intentionally empty — see remarks above. */ }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Throws when the server rejects the publish or (in <see cref="NatsDeliveryMode.JetStream"/>
    /// mode) the ack indicates failure, so the pipeline's own sink-failure handling logs it and
    /// increments the failure counter — the same as every other sink. In
    /// <see cref="NatsDeliveryMode.Core"/> mode there's no acknowledgement to fail on, so a
    /// dropped message there (e.g. no subscriber listening) is silent, same as any fire-and-forget
    /// NATS publisher.
    /// </remarks>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var subject = _options.Subject is { } selector ? selector(logEvent) : _options.SubjectName!;
        var headers = _options.IncludeHeaders ? BuildHeaders(logEvent) : new NatsHeaders();
        var payload = Serialize(logEvent, _options.MaxPayloadBytes);

        if (_jetStream is { } js)
        {
            headers["Nats-Msg-Id"] = _options.MessageId(logEvent);
            var ack = await js.PublishAsync(subject, payload, headers: headers, cancellationToken: ct)
                .ConfigureAwait(false);
            ack.EnsureSuccess();
        }
        else
        {
            await _connection.PublishAsync(subject, payload, headers: headers, cancellationToken: ct)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async ValueTask FlushAsync(CancellationToken ct = default) =>
        await _connection.PingAsync(ct).ConfigureAwait(false);

    private int _disposed;

    /// <inheritdoc/>
    /// <remarks>Safe to call more than once — only the first call flushes/disposes an owned connection.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (_ownsConnection && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            using var cts = new CancellationTokenSource(_options.FlushTimeout);
            try { await _connection.PingAsync(cts.Token).ConfigureAwait(false); }
            catch { /* best-effort drain before dispose */ }
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Verifies connectivity to the server with a round-trip ping, so a misconfigured
    /// <see cref="NatsLogSinkOptions.Url"/> (or an unreachable server) surfaces immediately — e.g.
    /// at app startup — instead of only showing up later on the first failed publish.
    /// </summary>
    /// <param name="timeout">How long to wait for a response. Default 10 seconds.</param>
    /// <param name="ct">Cancels the check before <paramref name="timeout"/> elapses.</param>
    /// <returns><c>true</c> if the server responded; <c>false</c> on any failure (unreachable, auth rejected, etc).</returns>
    public async Task<bool> TestConnectionAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        try
        {
            await _connection.PingAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static NatsHeaders BuildHeaders(LogEvent e)
    {
        var headers = new NatsHeaders
        {
            ["level"]    = e.Level.ToString(),
            ["category"] = e.Category ?? string.Empty,
        };

        object? eventId = e.EventId;
        if (eventId is not null)
            headers["eventId"] = eventId.ToString() ?? string.Empty;

        return headers;
    }

    // Same shape and the same truncate-then-drop-then-shrink strategy as KafkaLogSink.Serialize/
    // ShrinkToFit — see that file's remarks for the full rationale. Kept as near-identical code
    // (rather than a shared helper) so each sink's CLEF serialization stays independently
    // readable and independently verifiable against its own package's behavior.
    private static byte[] Serialize(LogEvent e, int? maxPayloadBytes)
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

        foreach (var (k, v) in e.Properties)
            obj[k] = v;

        var bytes = SerializeDictToJson(obj);
        return maxPayloadBytes is { } max && bytes.Length > max
            ? ShrinkToFit(obj, bytes, max)
            : bytes;
    }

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

        return bytes;
    }

    // AOT note: see RollingFileSink/KafkaLogSink for the full root cause — this used to build the
    // Dictionary above and hand it straight to JsonSerializer.SerializeToUtf8Bytes(obj, options),
    // which needs reflection metadata for each boxed property value's runtime type and throws
    // System.NotSupportedException under Native AOT. Fixed the same way: write JSON directly with
    // Utf8JsonWriter, reflection-free by construction, with each numeric type using the writer's
    // own native overload (no widening through Convert.ToInt64/ToDouble, which would lose precision
    // on a high-precision decimal).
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
