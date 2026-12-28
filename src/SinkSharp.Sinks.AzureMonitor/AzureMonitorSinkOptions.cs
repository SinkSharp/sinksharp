using Azure.Core;
using Azure.Identity;
using Azure.Monitor.Ingestion;

namespace SinkSharp.Sinks.AzureMonitor;

/// <summary>
/// Configuration for <see cref="AzureMonitorSink"/>.
/// </summary>
public sealed class AzureMonitorSinkOptions
{
    /// <summary>
    /// The Data Collection Endpoint (DCE) that accepts ingestion requests for your Data
    /// Collection Rule, e.g. <c>https://my-dce-xxxx.eastus-1.ingest.monitor.azure.com</c>.
    /// Found on the DCE resource's overview page in the Azure portal. Required unless
    /// <see cref="IngestionClient"/> is supplied.
    /// </summary>
    public Uri? Endpoint { get; init; }

    /// <summary>
    /// The immutable ID of the Data Collection Rule (DCR) to ingest through, e.g.
    /// <c>dcr-0123456789abcdef0123456789abcdef</c>. Found on the DCR resource's JSON view
    /// (<c>immutableId</c>) — not the DCR's display name. Always required, even when
    /// <see cref="IngestionClient"/> is supplied — a <see cref="LogsIngestionClient"/> isn't
    /// tied to one DCR, so this sink still passes it on every <c>UploadAsync</c> call it makes.
    /// </summary>
    public string? DataCollectionRuleId { get; init; }

    /// <summary>
    /// The stream name declared on the DCR that this sink's events are shaped for, e.g.
    /// <c>Custom-SinkSharpLogs_CL</c> for a custom table, or a built-in stream such as
    /// <c>Microsoft-Table-AppTraces</c>. The DCR's data flow decides which destination
    /// table (and, if a transform is configured, which column mapping) this stream feeds —
    /// see this package's README for the table schema <see cref="AzureMonitorLogRecordBuilder"/>
    /// assumes when no transform is configured. Required unless <see cref="IngestionClient"/>
    /// is supplied.
    /// </summary>
    public string? StreamName { get; init; }

    /// <summary>
    /// Credential used to authenticate to the Data Collection Endpoint. Default
    /// <see cref="DefaultAzureCredential"/> (managed identity in Azure, developer credentials
    /// locally via Azure CLI/Visual Studio/etc.) — the same credential chain most Azure SDKs
    /// default to. The DCR must grant this identity the <c>Monitoring Metrics Publisher</c>
    /// role (despite the name, this is the correct role for log ingestion via DCR) on the DCR
    /// resource itself. Ignored when <see cref="IngestionClient"/> is supplied.
    /// </summary>
    public TokenCredential Credential { get; init; } = new DefaultAzureCredential();

    /// <summary>
    /// Reuse an existing <see cref="LogsIngestionClient"/> instead of letting the sink build
    /// and own one. When supplied, <see cref="Endpoint"/> and <see cref="Credential"/> are
    /// ignored — construct the client with whatever endpoint, credential, and
    /// <c>LogsIngestionClientOptions</c> (retry policy, custom transport, etc.) you need.
    /// <see cref="DataCollectionRuleId"/> and <see cref="StreamName"/> are still required —
    /// they're passed to every <c>UploadAsync</c> call this sink makes.
    /// </summary>
    public LogsIngestionClient? IngestionClient { get; init; }

    /// <summary>
    /// Maximum number of events accumulated locally before one <c>UploadAsync</c> call.
    /// Default 250. This is independent of the Logs Ingestion API's own per-request size
    /// limit (1&#160;MB compressed) — <see cref="LogsIngestionClient"/> already splits an
    /// oversized batch into multiple HTTP requests on its own, so this setting is purely
    /// about how many events SinkSharp accumulates locally before calling it, not a wire-size
    /// cap you need to compute by hand.
    /// </summary>
    public int BatchSize { get; init; } = 250;

    /// <summary>
    /// Maximum time between automatic flushes regardless of batch fill level. Default 5
    /// seconds. Error and Critical events always flush immediately, same as every other
    /// batching SinkSharp sink.
    /// </summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Upper bound on a single <c>UploadAsync</c> call. Default 30 seconds. Bounds the sink's own
    /// lock-held flush, so a hung or very slow Data Collection Endpoint can't block every
    /// subsequent <see cref="AzureMonitorSink.EmitAsync"/> call indefinitely — the same role
    /// <c>SinkSharp.Sinks.OpenTelemetry</c>'s <c>ExportTimeout</c> and
    /// <c>SinkSharp.Sinks.Slack</c>'s <c>Timeout</c> play for their own HTTP calls. Independent of
    /// whatever retry policy the underlying <see cref="LogsIngestionClient"/>'s own HTTP pipeline
    /// already applies — set a custom retry policy via a bring-your-own <see cref="IngestionClient"/>
    /// if you need one; this is purely the ceiling on how long one flush is allowed to take.
    /// </summary>
    public TimeSpan UploadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Optional callback invoked when <see cref="LogsIngestionClient"/> reports that part of a
    /// batch failed to upload (e.g. a value that doesn't match the destination column's type)
    /// while the rest of the batch succeeded. Wired to <c>LogsUploadOptions.UploadFailed</c>
    /// internally. Default <c>null</c>, in which case a partial failure is silently accepted as
    /// a partial success — the alternative, failing the whole <c>EmitAsync</c> call over a few
    /// malformed records in an otherwise-successful batch, would take the rest of the batch down
    /// with it. Set this to at least log the dropped records somewhere; it does not change retry
    /// behavior, and the records it reports are gone either way — this is strictly after the
    /// fact (<see cref="Azure.Monitor.Ingestion.LogsUploadFailedEventArgs.FailedLogs"/> and
    /// <see cref="Azure.Monitor.Ingestion.LogsUploadFailedEventArgs.Exception"/>).
    /// </summary>
    public Action<Azure.Monitor.Ingestion.LogsUploadFailedEventArgs>? OnUploadError { get; init; }

    /// <summary>
    /// Maximum length, in characters, for the uploaded <c>Message</c> and <c>Exception</c>
    /// fields, and for any string value inside <c>Properties</c>, before this sink truncates it
    /// rather than uploading it as-is (the original event in memory is never modified — only the
    /// uploaded copy is truncated). Default 32,000 — just under the ~32,768-character cap Log
    /// Analytics enforces on a custom table's <c>string</c> columns, so an oversized field gets a
    /// visible "…(truncated)" marker from this sink instead of a silent server-side cut or,
    /// depending on the destination table/transform, a rejected row. Set to <c>null</c> to disable
    /// truncation and upload every field as-is.
    /// </summary>
    public int? MaxFieldLength { get; init; } = 32_000;
}
