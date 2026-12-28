using Azure.Monitor.Ingestion;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.AzureMonitor;

/// <summary>
/// Pushes log events directly to Azure Monitor (Log Analytics) via a Data Collection Rule (DCR),
/// using the Azure Monitor Logs Ingestion API — no Log Analytics agent, no intermediate Event Hub
/// or storage account, and no dependency on the older (and now legacy) HTTP Data Collector API.
/// </summary>
/// <remarks>
/// Batches locally the same way <c>SinkSharp.Sinks.OpenTelemetry</c>'s OTLP sink does: events
/// accumulate up to <see cref="AzureMonitorSinkOptions.BatchSize"/> or
/// <see cref="AzureMonitorSinkOptions.FlushInterval"/>, whichever comes first, with Error and
/// Critical events flushing immediately. <see cref="LogsIngestionClient"/> itself still splits an
/// oversized batch into multiple HTTP requests and gzip-compresses the body — this sink's batching
/// is purely about cutting down how many separate client calls get made, not about working around
/// the ingestion API's own request-size limit.
/// </remarks>
public sealed class AzureMonitorSink : ISink, IAsyncDisposable
{
    private readonly AzureMonitorSinkOptions _options;
    private readonly LogsIngestionClient     _client;
    private readonly bool                    _ownsClient;
    private readonly string                  _ruleId;
    private readonly string                  _streamName;
    private readonly List<AzureMonitorLogRecord> _buffer;
    private readonly SemaphoreSlim           _lock;
    private readonly CancellationTokenSource _cts;
    private readonly Task                    _flushLoop;
    private          bool                    _disposed;

    /// <inheritdoc/>
    public string Name => "AzureMonitor";

    /// <summary>
    /// Whether it's safe to retry a cancelled-while-in-flight call. The upload goes through
    /// Azure's standard HTTP pipeline (same category as the Slack/Teams/OTel HTTP sinks) rather
    /// than being handed off to an independent transport the way Kafka's produce call is, so this
    /// keeps the interface's default of <c>true</c> — see the remarks on
    /// <see cref="ISink.SupportsSafeShutdownRetry"/> for the distinction.
    /// </summary>
    public bool SupportsSafeShutdownRetry => true;

    /// <summary>Creates an <see cref="AzureMonitorSink"/> with the given <paramref name="options"/>.</summary>
    public AzureMonitorSink(AzureMonitorSinkOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));

        if (options.IngestionClient is { } suppliedClient)
        {
            _client     = suppliedClient;
            _ownsClient = false;
        }
        else
        {
            if (options.Endpoint is null)
                throw new ArgumentException($"{nameof(options.Endpoint)} is required unless {nameof(options.IngestionClient)} is supplied.", nameof(options));

            _client     = new LogsIngestionClient(options.Endpoint, options.Credential);
            _ownsClient = true;
        }

        _ruleId     = options.DataCollectionRuleId
            ?? throw new ArgumentException($"{nameof(options.DataCollectionRuleId)} is required.", nameof(options));
        _streamName = options.StreamName
            ?? throw new ArgumentException($"{nameof(options.StreamName)} is required.", nameof(options));

        _buffer = new List<AzureMonitorLogRecord>(options.BatchSize);
        _lock   = new SemaphoreSlim(1, 1);
        _cts    = new CancellationTokenSource();

        _flushLoop = RunFlushLoopAsync(_cts.Token);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The <see cref="LogEvent"/> received here is fully enriched and PII-masked — SinkSharp's
    /// enrichment and masking pipeline runs before <see cref="EmitAsync"/> is called. Error and
    /// Critical events flush the buffer immediately.
    /// </remarks>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var record = AzureMonitorLogRecordBuilder.Build(logEvent);

        await _lock.WaitAsync(ct);
        try
        {
            _buffer.Add(record);
            var flushNow =
                logEvent.Level >= LogLevel.Error ||
                _buffer.Count  >= _options.BatchSize;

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

        LogsUploadOptions? uploadOptions = null;
        if (_options.OnUploadError is { } onUploadError)
        {
            uploadOptions = new LogsUploadOptions();
            uploadOptions.UploadFailed += args =>
            {
                onUploadError(args);
                return Task.CompletedTask;
            };
        }

        // A failure here (RequestFailedException, auth failure, DCE unreachable) propagates up
        // through EmitAsync/FlushAsync to LogPipeline's own per-sink OnSinkFailure/
        // SinkFailureCount isolation — not swallowed here, same as every other SinkSharp network
        // sink. OnUploadError above is strictly for a *partial* per-record failure inside an
        // otherwise-successful upload, which the client does not throw for.
        await _client.UploadAsync(_ruleId, _streamName, batch, uploadOptions, ct);
    }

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

        _cts.Cancel();
        try { await _flushLoop; } catch { /* already cancelled */ }

        await FlushAsync(CancellationToken.None);

        _cts.Dispose();
        _lock.Dispose();

        // The sink never disposes a caller-supplied client (same convention as
        // KafkaLogSinkOptions.Producer) — LogsIngestionClient itself doesn't implement
        // IDisposable/IAsyncDisposable (its HttpClient-based pipeline is shared and reused the
        // way every other Azure SDK client's is), so there's nothing to dispose either way; this
        // check exists so a future SDK version adding disposal doesn't change this sink's
        // ownership contract silently.
        _ = _ownsClient;
    }
}
