# SinkSharp.Enrichers.Azure

Azure context enricher for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core). Stamps region, resource group, deployment slot, and pod name on every log event — zero runtime cost (reads at startup).

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Enrichers.Azure
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WithCorrelationId()
    .WithEnvironment(appName, env)
    .WithAzureContext()                // ← add this
    .WriteTo(new ColoredConsoleSink()));
```

## Properties added

| Property | Source env var | Platform |
|---|---|---|
| `AzureSiteName` | `WEBSITE_SITE_NAME` | App Service |
| `AzureSlot` | `WEBSITE_SLOT_NAME` | App Service |
| `AzureRegion` | `REGION_NAME` | App Service |
| `AzureResourceGroup` | `WEBSITE_RESOURCE_GROUP` | App Service |
| `K8sPodName` | `POD_NAME` | AKS / Container Apps |
| `K8sNamespace` | `POD_NAMESPACE` | AKS / Container Apps |

All values cached at startup — no `Environment.GetEnvironmentVariable` call per log event.

[GitHub](https://github.com/prabhu/sinksharp) · MIT licence
