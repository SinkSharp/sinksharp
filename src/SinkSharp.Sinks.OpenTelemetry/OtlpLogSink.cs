using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// SinkSharp sink that exports log events to any OpenTelemetry-compatible backend
/// via OTLP (OpenTelemetry Protocol) — gRPC or HTTP/Protobuf.
///
/// <para>
/// Unlike the standard <c>builder.Logging.AddOpenTelemetry()</c> MEL bridge,
/// <see cref="OtlpLogSink"/> receives events directly from SinkSharp's drainer
/// thread — after enrichers have run and PII has been masked. This guarantees:
/// </para>
/// <list type="bullet">
///   <item>PII never leaves the process — masking happens before OTLP write</item>
///   <item>CorrelationId, UserId, RequestPath, ElapsedMs on every log record</item>
///   <item>Zero caller-thread blocking — events processed on SinkSharp drainer</item>
///   <item>Independent of the MEL provider chain — no registration conflicts</item>
/// </list>
///
/// <para><b>Quick start:</b></para>
/// <code>
/// builder.Services.AddSinkSharp(options => options
///     .WithCorrelationId()
///     .WithEnvironment("MyApp", env)
///     .WithPiiMasking()
///     .WriteTo(new ColoredConsoleSink(), LogLevel.Debug)
///     .WriteTo(new OtlpLogSink(new OtlpLogSinkOptions
///     {
///         Endpoint              = new Uri("http://localhost:4317"),
///         Protocol              = OtlpProtocol.Grpc,
///         ServiceName           = "MyApp",
///         ServiceVersion        = "1.0.0",
///         DeploymentEnvironment = env,
///     }), LogLevel.Information));
/// </code>
///
/// <para><b>Supported backends (same endpoint, zero per-backend code):</b></para>
/// <list type="bullet">
///   <item>Jaeger — <c>http://jaeger:4317</c> (gRPC)</item>
///   <item>Grafana Loki — via OTel Collector → <c>http://otel-collector:4317</c></item>
///   <item>Datadog Agent — <c>http://datadog-agent:4317</c> (gRPC)</item>
///   <item>Datadog OTLP intake — <c>https://http-intake.logs.datadoghq.com/api/v2/logs</c> + <c>DD-API-KEY</c> header</item>
///   <item>New Relic — <c>https://otlp.nr-data.net:4317</c> + <c>api-key</c> header</item>
///   <item>Honeycomb — <c>https://api.honeycomb.io</c> + <c>x-honeycomb-team</c> header</item>
///   <item>Azure Monitor — via Azure Monitor OTel Collector exporter</item>
///   <item>Any self-hosted OTel Collector</item>
/// </list>
/// </summary>
public sealed class OtlpLogSink : ISink, IAsyncDisposable
{
    private readonly OtlpLogSinkOptions        _options;
    private readonly OtlpExporter             _exporter;
    private readonly List<OtlpLogRecord>      _buffer;
    private readonly SemaphoreSlim            _lock;
    private readonly CancellationTokenSource  _cts;
    private readonly Task                     _flushLoop;
    private          bool                     _disposed;

    /// <inheritdoc/>
    public string Name => "OtlpLog";

    /// <summary>
    /// Creates an <see cref="OtlpLogSink"/> with the given <paramref name="options"/>.
    /// </summary>
    public OtlpLogSink(OtlpLogSinkOptions options)
    {
        _options  = options ?? throw new ArgumentNullException(nameof(options));
        _exporter = new OtlpExporter(options);
        _buffer   = new List<OtlpLogRecord>(options.BatchSize);
        _lock     = new SemaphoreSlim(1, 1);
        _cts      = new CancellationTokenSource();

        // Background flush loop — sends accumulated events on FlushInterval
        _flushLoop = RunFlushLoopAsync(_cts.Token);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The <see cref="LogEvent"/> received here is fully enriched and PII-masked —
    /// SinkSharp's enrichment and masking pipeline runs before <see cref="EmitAsync"/>
    /// is called. Error and Critical events flush the buffer immediately.
    /// </remarks>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var record = OtlpLogRecordBuilder.Build(logEvent);

        await _lock.WaitAsync(ct);
        try
        {
            _buffer.Add(record);
            bool flushNow =
                logEvent.Level >= LogLevel.Error ||          // immediate flush for Error/Critical
                _buffer.Count  >= _options.BatchSize;       // batch full

            if (flushNow)
                await FlushInternalAsync(ct);
        }
        finally { _lock.Release(); }
    }

    /// <inheritdoc/>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try { await FlushInternalAsync(ct); }
        finally { _lock.Release(); }
    }

    private async Task FlushInternalAsync(CancellationToken ct)
    {
        if (_buffer.Count == 0) return;
        var batch = _buffer.ToArray();
        _buffer.Clear();
        await _exporter.ExportAsync(batch, ct);
    }

    // Timer-based background flush — fires every FlushInterval
    private async Task RunFlushLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_options.FlushInterval, ct);
                await FlushAsync(ct);
            }
        }
        catch (OperationCanceledException) { /* normal shutdown */ }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        // Stop the flush loop
        _cts.Cancel();
        try { await _flushLoop; } catch { /* already cancelled */ }

        // Drain remaining events
        await FlushAsync(CancellationToken.None);

        _cts.Dispose();
        _lock.Dispose();
        await _exporter.DisposeAsync();
    }
}
