# SinkSharp.AzureMonitorSample

Manual smoke test for `SinkSharp.Sinks.AzureMonitor` — pushes a few real events to a real Log
Analytics workspace via a Data Collection Rule. Not part of the automated test suite
(`AzureMonitorSinkTests.cs` already covers the sink's batching/flush/error-propagation logic
against a mocked `LogsIngestionClient`, so no Azure resources are needed for that). This sample
is for confirming your own DCE/DCR/table setup actually works end to end.

## One-time Azure setup

See the [`SinkSharp.Sinks.AzureMonitor` README](../../src/SinkSharp.Sinks.AzureMonitor/README.md#one-time-azure-setup)
for the full walkthrough. Short version:

1. A Log Analytics workspace.
2. A custom table ending in `_CL` (e.g. `SinkSharpLogs_CL`) with the columns listed there.
3. A Data Collection Endpoint (DCE).
4. A Data Collection Rule (DCR) with a stream (e.g. `Custom-SinkSharpLogs_CL`) feeding that table.
5. Grant your identity the **Monitoring Metrics Publisher** role on the DCR.

## Run it

Authenticate locally first (`DefaultAzureCredential` picks this up automatically):

```bash
az login
```

Then set the two required environment variables and run:

```bash
# PowerShell
$env:AZURE_DCE_ENDPOINT = "https://my-dce-xxxx.eastus-1.ingest.monitor.azure.com"
$env:AZURE_DCR_IMMUTABLE_ID = "dcr-0123456789abcdef0123456789abcdef"
dotnet run

# bash
export AZURE_DCE_ENDPOINT="https://my-dce-xxxx.eastus-1.ingest.monitor.azure.com"
export AZURE_DCR_IMMUTABLE_ID="dcr-0123456789abcdef0123456789abcdef"
dotnet run
```

`AZURE_STREAM_NAME` is optional and defaults to `Custom-SinkSharpLogs_CL` — set it if your DCR
uses a different stream name.

Running via Visual Studio (F5) instead of `dotnet run`? Fill the same three variables in under
`Properties/launchSettings.json` rather than setting them in a terminal — Visual Studio doesn't
inherit a shell's `$env:`/`export` assignments.

## All `AzureMonitorSinkOptions` — what this sample sets vs. what's available

This sample only sets a handful of options to keep it short. Here's the full set, so you know
what else you can tweak:

| Option | Default | This sample | What it does |
|---|---|---|---|
| `Endpoint` | *(required)* | from `AZURE_DCE_ENDPOINT` | The DCE URL that accepts ingestion requests. |
| `DataCollectionRuleId` | *(required)* | from `AZURE_DCR_IMMUTABLE_ID` | The DCR's immutable ID (`dcr-...`), not its display name. |
| `StreamName` | *(required)* | from `AZURE_STREAM_NAME`, or `Custom-SinkSharpLogs_CL` if unset | Which stream on the DCR these events are shaped for. |
| `Credential` | `new DefaultAzureCredential()` | left at default | Auth chain: managed identity in Azure, your `az login`/Visual Studio session locally. Swap for `ClientSecretCredential`, `ManagedIdentityCredential`, etc. if you need a specific one. |
| `IngestionClient` | `null` | left at default (not set) | Bring your own `LogsIngestionClient` instead of letting the sink build one — lets you set a custom retry policy, transport, or `LogsIngestionClientOptions`. When set, `Endpoint`/`Credential` are ignored (`DataCollectionRuleId`/`StreamName` are still required). |
| `BatchSize` | `250` | **`10`** — small on purpose, so this sample flushes promptly instead of waiting for 250 events that will never arrive | Max events buffered locally before one `UploadAsync` call. |
| `FlushInterval` | `5s` | **`3s`** | Max time between automatic flushes regardless of batch fill level. Error/Critical always flush immediately regardless of this setting. |
| `UploadTimeout` | `30s` | **`15s`** | Upper bound on a single `UploadAsync` call, so a hung/slow DCE can't block every subsequent log call indefinitely. |
| `OnUploadError` | `null` | set — prints rejected-record count + exception message | Callback for when part of a batch is rejected (e.g. a value that doesn't match the destination column's type) while the rest succeeds. Without it, a partial failure is silently accepted. |
| `MaxFieldLength` | `32,000` | left at default | Truncates `Message`/`Exception`/string `Properties` values over this length before upload (just under Log Analytics' ~32,768-char column cap). Set to `null` to disable truncation entirely. |

There's also `TestConnectionAsync(TimeSpan? timeout = null, CancellationToken ct = default)` on
`AzureMonitorSink` itself (not an options property) — this sample calls it with no arguments,
which uses its own default 10-second timeout, independent of `UploadTimeout` above.

## What it does

First calls `TestConnectionAsync()`, which uploads one real test row (`Category =
"SinkSharp.ConnectivityTest"`) to verify your DCE/DCR/stream/credential are all wired up
correctly — prints "Connected" or "FAILED" accordingly before anything else runs. If this fails,
fix that before worrying about the rest (it's almost always the DCE endpoint, the DCR's immutable
ID, or a missing **Monitoring Metrics Publisher** role assignment).

Then logs an Information, a Warning, an Error (with an attached exception), and a Critical event,
and waits for the batched upload to actually complete before exiting. Query your table in Log
Analytics afterward to confirm — you should see 5 rows total (the connectivity test plus the 4
logged events):

```kusto
SinkSharpLogs_CL
| where TimeGenerated > ago(5m)
| order by TimeGenerated desc
```

Allow a minute or two — Log Analytics ingestion isn't instant, even once the upload call itself
has succeeded. The connectivity-test row is tagged so you can filter it out or delete it:

```kusto
SinkSharpLogs_CL
| where TimeGenerated > ago(5m) and Category != "SinkSharp.ConnectivityTest"
| order by TimeGenerated desc
```
