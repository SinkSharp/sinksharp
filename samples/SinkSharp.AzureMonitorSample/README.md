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

## What it does

Logs an Information, a Warning, an Error (with an attached exception), and a Critical event,
then waits for the batched upload to actually complete before exiting. Query your table in Log
Analytics afterward to confirm:

```kusto
SinkSharpLogs_CL
| where TimeGenerated > ago(5m)
| order by TimeGenerated desc
```

Allow a minute or two — Log Analytics ingestion isn't instant, even once the upload call itself
has succeeded.
