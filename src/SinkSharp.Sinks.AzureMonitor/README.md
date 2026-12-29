# SinkSharp.Sinks.AzureMonitor

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.AzureMonitor.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.AzureMonitor)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Azure Monitor sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9 and .NET 10.

Pushes log events directly to a Log Analytics workspace via a Data Collection Rule (DCR), using the Azure Monitor Logs Ingestion API. No Log Analytics agent, no Event Hub or storage account in between, and no dependency on the older (now legacy) HTTP Data Collector API.

## One-time Azure setup

This package talks to resources you create once, outside your app:

1. **A Log Analytics workspace** (or reuse an existing one).
2. **A custom table** in that workspace to hold SinkSharp's events — e.g. `SinkSharpLogs_CL`
   (custom tables must end in `_CL`). Create it with these columns (see
   [Field mapping](#field-mapping) below for why):

   | Column | Type |
   |---|---|
   | TimeGenerated | datetime |
   | Level | string |
   | Message | string |
   | Category | string |
   | CorrelationId | string |
   | TraceId | string |
   | SpanId | string |
   | Exception | string |
   | Properties | dynamic |

3. **A Data Collection Endpoint (DCE)** — accepts the ingestion HTTP requests.
4. **A Data Collection Rule (DCR)** with a custom stream (e.g. `Custom-SinkSharpLogs_CL`) whose
   data flow sends that stream straight to your table (no transform needed if your table matches
   the schema above — add a KQL transform on the DCR instead if you'd rather use your own column
   names or types).
5. **Grant your app's identity the `Monitoring Metrics Publisher` role** on the DCR resource
   (despite the name, this is the correct role for DCR-based log ingestion, not just metrics).

The [Azure Monitor Logs Ingestion API documentation](https://learn.microsoft.com/azure/azure-monitor/logs/logs-ingestion-api-overview)
walks through all four resources end to end, including the `az monitor data-collection rule
create` CLI form if you'd rather script it than use the portal.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.AzureMonitor
```

## Usage

```csharp
using Azure.Identity;
using SinkSharp.Sinks.AzureMonitor;

builder.Services.AddSinkSharp(options => options
    .WriteTo(new AzureMonitorSink(new AzureMonitorSinkOptions
    {
        Endpoint             = new Uri("https://my-dce-xxxx.eastus-1.ingest.monitor.azure.com"),
        DataCollectionRuleId = "dcr-0123456789abcdef0123456789abcdef",
        StreamName           = "Custom-SinkSharpLogs_CL",
        // Credential defaults to DefaultAzureCredential() — managed identity in Azure,
        // your own Azure CLI/Visual Studio login locally. Override only if you need a
        // specific credential (ClientSecretCredential, ManagedIdentityCredential with a
        // user-assigned identity's client ID, etc.)
    }), LogLevel.Information));
```

That's it — every event at or above the configured minimum level is batched locally and uploaded
to your DCR stream.

### Bring your own `LogsIngestionClient`

```csharp
var client = new LogsIngestionClient(
    new Uri("https://my-dce-xxxx.eastus-1.ingest.monitor.azure.com"),
    new ManagedIdentityCredential("<user-assigned-identity-client-id>"),
    new LogsIngestionClientOptions { Audience = LogsIngestionAudience.AzureChina }); // sovereign cloud, custom retry policy, etc.

options.WriteTo(new AzureMonitorSink(new AzureMonitorSinkOptions
{
    IngestionClient      = client,
    DataCollectionRuleId = "dcr-0123456789abcdef0123456789abcdef",
    StreamName           = "Custom-SinkSharpLogs_CL",
}), LogLevel.Information);
```

## Field mapping

| SinkSharp `LogEvent` field | JSON field uploaded |
|---|---|
| `Timestamp` | `TimeGenerated` |
| `Level` | `Level` (string: `Trace`/`Debug`/`Information`/`Warning`/`Error`/`Critical`) |
| `RenderedMessage` (falls back to `MessageTemplate` if empty) | `Message` |
| `Category` | `Category` |
| `CorrelationId` | `CorrelationId` |
| `TraceId` / `SpanId` | `TraceId` / `SpanId` |
| `Exception` (`ToString()`) | `Exception` |
| `Properties` (full bag — includes `CorrelationId`/`trace.id`/`span.id` again, alongside the dedicated columns above, same as `SinkSharp.Sinks.OpenTelemetry`'s attribute mapping) | `Properties` (dynamic) |

If your table or DCR transform uses different column names or types, add a KQL transform on the
DCR — this package's JSON shape never has to match your table directly.

## Configuration reference

| Option | Default | Notes |
|---|---|---|
| `Endpoint` | — | Required unless `IngestionClient` is supplied |
| `DataCollectionRuleId` | — | Always required |
| `StreamName` | — | Always required |
| `Credential` | `DefaultAzureCredential` | Ignored when `IngestionClient` is supplied |
| `IngestionClient` | `null` | Bring your own `LogsIngestionClient` |
| `BatchSize` | 250 | Events accumulated locally before one `UploadAsync` call |
| `FlushInterval` | 5s | Error/Critical events always flush immediately |
| `UploadTimeout` | 30s | Bounds a single `UploadAsync` call so a hung/slow DCE can't block every later `EmitAsync` indefinitely |
| `OnUploadError` | `null` | Called on a partial per-record upload failure; doesn't affect retries |
| `MaxFieldLength` | 32,000 chars | Truncates `Message`/`Exception`/string `Properties` values over this length (just under Log Analytics' own ~32,768-char column cap); `null` disables truncation |

### Verifying connectivity at startup

```csharp
var sink = new AzureMonitorSink(options);
var ok = await sink.TestConnectionAsync();
```

Uploads one real, clearly-tagged test record (`Category = "SinkSharp.ConnectivityTest"`) through
the full configured chain — credential, DCE reachability, DCR ID, and stream name — so a
misconfiguration surfaces immediately rather than on the first dropped production log. There's no
separate "ping" endpoint on the Logs Ingestion API the way some sinks can check connectivity
without touching the destination, so this does write one row to your table; it's tagged so you can
filter or delete it.

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.2.2 |
| Azure.Monitor.Ingestion | ≥ 1.1.2 |
| Azure.Identity | ≥ 1.13.1 |

## Release notes

### v1.0.0
- Initial release — `AzureMonitorSink` pushes log events to a Log Analytics workspace via a Data Collection Rule, using the Azure Monitor Logs Ingestion API
- Local batching (`BatchSize`/`FlushInterval`), with Error/Critical events always flushing immediately
- Bring your own `LogsIngestionClient` via `IngestionClient`, or let the sink build one from `Endpoint`/`Credential`
- `OnUploadError` for observing a partial per-record upload failure without affecting retry behavior
- `UploadTimeout` bounds a single upload call so a hung/slow Data Collection Endpoint can't block every later `EmitAsync` call
- `TestConnectionAsync()` verifies the whole configured chain (credential, DCE, DCR ID, stream name) up front instead of discovering a bad config on the first dropped log
- `MaxFieldLength` truncates oversized `Message`/`Exception`/`Properties` values instead of letting them hit Log Analytics' own column-size cap

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
