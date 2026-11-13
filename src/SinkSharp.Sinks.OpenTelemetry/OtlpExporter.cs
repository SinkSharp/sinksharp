using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using SinkSharp.Sinks.OpenTelemetry.Proto;

namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// Sends batches of OTLP log records to the configured endpoint via gRPC or HTTP/Protobuf.
///
/// <para>
/// Does NOT depend on the OpenTelemetry SDK or Google.Protobuf.
/// Uses manual Protobuf varint encoding and <c>System.Net.Http.HttpClient</c> for transport
/// — the same zero-SDK-dependency approach as Serilog.Sinks.OpenTelemetry.
/// This ensures the export path is completely independent of the MEL logging pipeline
/// and works reliably regardless of how the host application configures its logging.
/// </para>
///
/// <para><b>Transport:</b></para>
/// <list type="bullet">
///   <item><see cref="OtlpProtocol.Grpc"/> — binary Protobuf over HTTP/2 gRPC (port 4317).
///   Compatible with Jaeger, OTel Collector, and all gRPC-capable backends.</item>
///   <item><see cref="OtlpProtocol.HttpProtobuf"/> — binary Protobuf over HTTP/1.1 POST
///   to <c>/v1/logs</c> (port 4318). Compatible with OTel Collector, Grafana Loki OTLP
///   endpoint, Datadog, New Relic, Honeycomb, and Azure Monitor.</item>
/// </list>
///
/// <para><b>Retry behaviour:</b> transient failures (network timeout, 503, 429) are
/// retried up to <see cref="OtlpLogSinkOptions.RetryCount"/> times with exponential
/// back-off (1s → 2s → 4s). Non-transient failures (400, 401, 403) are dropped — no retry.</para>
/// </summary>
internal sealed class OtlpExporter : IAsyncDisposable
{
    private readonly OtlpLogSinkOptions _options;
    private readonly HttpClient         _http;
    private          bool               _disposed;

    // Resource attributes built once — sent with every OTLP export batch
    private readonly IReadOnlyList<(string Key, object Value)> _resourceAttrs;

    internal OtlpExporter(OtlpLogSinkOptions options)
    {
        _options  = options;
        _resourceAttrs = BuildResourceAttrs(options);
        _http     = BuildHttpClient(options);
    }

    /// <summary>
    /// Exports a batch of log records using binary Protobuf over gRPC or HTTP.
    /// </summary>
    internal async Task ExportAsync(
        IReadOnlyList<OtlpLogRecord> records,
        CancellationToken ct = default)
    {
        if (records.Count == 0) return;

        var protoBytes = BuildProtobuf(records);

        if (_options.Protocol == OtlpProtocol.Grpc)
            await ExportGrpcAsync(protoBytes, ct);
        else
            await ExportHttpAsync(protoBytes, ct);
    }

    // ── Protobuf request builder (uses vendored OtlpSerializer) ─────────────
    private byte[] BuildProtobuf(IReadOnlyList<OtlpLogRecord> records)
    {
        var dtos = records.Select(r => new OtlpLogRecordDto(
            TimeUnixNano:   r.TimeUnixNano,
            SeverityNumber: MapSeverity(r.SeverityNumber),
            SeverityText:   r.SeverityText,
            Body:           r.Body ?? "",
            Attributes:     r.Attributes
                             .Where(kv => kv.Value is not null)
                             .Select(kv => (kv.Key, kv.Value))
                             .ToList()
        )).ToList();

        return OtlpSerializer.Serialize(dtos, _resourceAttrs);
    }

    private static OtlpSeverityNumber MapSeverity(int n) => n switch
    {
        1  => OtlpSeverityNumber.Trace,
        5  => OtlpSeverityNumber.Debug,
        9  => OtlpSeverityNumber.Info,
        13 => OtlpSeverityNumber.Warn,
        17 => OtlpSeverityNumber.Error,
        21 => OtlpSeverityNumber.Fatal,
        _  => OtlpSeverityNumber.Unspecified,
    };

    // ── gRPC export (binary Protobuf over HTTP/2) ────────────────────────────
    private async Task ExportGrpcAsync(byte[] protoBytes, CancellationToken ct)
    {
        var content = BuildGrpcContent(protoBytes);

        var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_options.Endpoint,
                "/opentelemetry.proto.collector.logs.v1.LogsService/Export"))
        {
            Version       = new Version(2, 0),
            // RequestVersionOrHigher ensures HTTP/2 is used even for plain http:// endpoints.
            // Without this, .NET may negotiate HTTP/1.1 and gRPC will fail.
            VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
            Content       = content,
        };
        httpRequest.Headers.Add("te", "trailers");

        await SendWithRetryAsync(httpRequest, ct);
    }

    // Wraps binary Protobuf in a gRPC frame:
    // 1 byte  — compression flag (0 = uncompressed)
    // 4 bytes — big-endian message length
    // N bytes — binary Protobuf message
    private static ByteArrayContent BuildGrpcContent(byte[] protoBytes)
    {
        var frame = new byte[5 + protoBytes.Length];
        frame[0] = 0; // not compressed
        frame[1] = (byte)(protoBytes.Length >> 24);
        frame[2] = (byte)(protoBytes.Length >> 16);
        frame[3] = (byte)(protoBytes.Length >>  8);
        frame[4] = (byte) protoBytes.Length;
        protoBytes.CopyTo(frame, 5);

        var content = new ByteArrayContent(frame);
        content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/grpc+proto");
        return content;
    }

    // ── HTTP/Protobuf export (binary Protobuf over HTTP/1.1) ─────────────────
    private async Task ExportHttpAsync(byte[] protoBytes, CancellationToken ct)
    {
        var endpoint = _options.Endpoint;
        if (!endpoint.AbsolutePath.TrimEnd('/').EndsWith("/v1/logs"))
            endpoint = new Uri(endpoint.ToString().TrimEnd('/') + "/v1/logs");

        var content = new ByteArrayContent(protoBytes);
        content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-protobuf");

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = content
        };

        await SendWithRetryAsync(request, ct);
    }

    // ── Resource attributes ───────────────────────────────────────────────────
    private static IReadOnlyList<(string Key, object Value)> BuildResourceAttrs(OtlpLogSinkOptions options)
    {
        var attrs = new List<(string, object)>();
        if (!string.IsNullOrEmpty(options.ServiceName))
            attrs.Add(("service.name", options.ServiceName));
        if (!string.IsNullOrEmpty(options.ServiceVersion))
            attrs.Add(("service.version", options.ServiceVersion));
        if (!string.IsNullOrEmpty(options.DeploymentEnvironment))
            attrs.Add(("deployment.environment", options.DeploymentEnvironment));
        attrs.Add(("telemetry.sdk.name",     "SinkSharp"));
        attrs.Add(("telemetry.sdk.language", "dotnet"));
        return attrs;
    }

    // ── Retry logic ───────────────────────────────────────────────────────────
    private async Task SendWithRetryAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var attempt = 0;
        while (true)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(_options.ExportTimeout);

                HttpResponseMessage resp;
                if (attempt == 0)
                {
                    resp = await _http.SendAsync(request, cts.Token);
                }
                else
                {
                    var retry = await CloneRequestAsync(request);
                    resp = await _http.SendAsync(retry, cts.Token);
                }

                if (resp.IsSuccessStatusCode) return;

                // Non-transient — drop, no retry
                if ((int)resp.StatusCode is 400 or 401 or 403 or 404)
                {
                    var body = await resp.Content.ReadAsStringAsync(ct);
                    Console.Error.WriteLine(
                        $"[SinkSharp.OtlpLogSink] Export failed ({resp.StatusCode}): {body[..Math.Min(200, body.Length)]}");
                    return;
                }
                // Transient (429, 503 etc) — fall through to retry
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Console.Error.WriteLine("[SinkSharp.OtlpLogSink] Export timed out.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SinkSharp.OtlpLogSink] Export error: {ex.Message}");
            }

            if (++attempt > _options.RetryCount) return;

            var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
            await Task.Delay(delay, ct);
        }
    }

    private static async Task<HttpRequestMessage> CloneRequestAsync(HttpRequestMessage original)
    {
        var clone   = new HttpRequestMessage(original.Method, original.RequestUri);
        clone.Version = original.Version;
        foreach (var h in original.Headers)
            clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
        if (original.Content is not null)
        {
            var body = await original.Content.ReadAsByteArrayAsync();
            clone.Content = new ByteArrayContent(body);
            foreach (var h in original.Content.Headers)
                clone.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }
        return clone;
    }

    // ── HTTP client ───────────────────────────────────────────────────────────
    private static HttpClient BuildHttpClient(OtlpLogSinkOptions options)
    {
        var inner = new SocketsHttpHandler
        {
            PooledConnectionLifetime      = TimeSpan.FromMinutes(5),
            ConnectTimeout                = TimeSpan.FromSeconds(10),
            // Required for gRPC over plain HTTP (non-TLS).
            // Without this, .NET downgrades to HTTP/1.1 for http:// URLs
            // and the gRPC server rejects the request with a connection error.
            EnableMultipleHttp2Connections = true,
        };
        // OtlpSuppressingHandler prevents AddHttpClientInstrumentation from
        // creating child spans for the sink's own export calls in Jaeger.
        var client = new HttpClient(new OtlpSuppressingHandler(inner))
        {
            Timeout = options.ExportTimeout + TimeSpan.FromSeconds(5),
        };
        if (options.Headers is { Count: > 0 })
            foreach (var kv in options.Headers)
                client.DefaultRequestHeaders.TryAddWithoutValidation(kv.Key, kv.Value);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}

/// <summary>
/// HTTP message handler that suppresses OpenTelemetry Activity propagation
/// for outbound OTLP export requests made by <see cref="OtlpLogSink"/>.
/// Prevents <c>AddHttpClientInstrumentation</c> from creating child spans
/// for the sink's own export calls — same approach as the official OTel .NET SDK.
/// </summary>
internal sealed class OtlpSuppressingHandler : DelegatingHandler
{
    internal OtlpSuppressingHandler(HttpMessageHandler inner) : base(inner) { }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var previous = Activity.Current;
        Activity.Current = null;
        try   { return base.SendAsync(request, cancellationToken); }
        finally { Activity.Current = previous; }
    }
}
