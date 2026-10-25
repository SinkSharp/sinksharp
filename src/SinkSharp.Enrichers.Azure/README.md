# SinkSharp.Enrichers.Azure

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Enrichers.Azure.svg)](https://www.nuget.org/packages/SinkSharp.Enrichers.Azure)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Azure context enricher for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).
Stamps **region, resource group, deployment slot, and pod name** on every log event.
Reads Azure environment variables **once at startup** — zero runtime cost per event.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Enrichers.Azure
```

## Usage — one line

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WithCorrelationId()
    .WithEnvironment(appName, env)
    .WithAzureContext()              // ← add this
    .WriteTo(new ColoredConsoleSink()));
```

No configuration needed. Works on App Service, AKS, Container Apps, and Azure Functions automatically.

## Properties added per platform

| Property | Env var | Platform |
|---|---|---|
| `AzureSiteName` | `WEBSITE_SITE_NAME` | App Service, Functions |
| `AzureSlot` | `WEBSITE_SLOT_NAME` | Deployment slots |
| `AzureRegion` | `REGION_NAME` | App Service, Functions |
| `AzureResourceGroup` | `WEBSITE_RESOURCE_GROUP` | App Service, Functions |
| `K8sPodName` | `POD_NAME` | AKS, Container Apps |
| `K8sNamespace` | `POD_NAMESPACE` | AKS, Container Apps |

## AKS — add to Deployment yaml

```yaml
env:
  - name: POD_NAME
    valueFrom:
      fieldRef:
        fieldPath: metadata.name
  - name: POD_NAMESPACE
    valueFrom:
      fieldRef:
        fieldPath: metadata.namespace
```

## Multi-pod debugging

With 10 AKS replicas, every log event shows which exact pod logged it.
Filter the SinkSharp dashboard by `K8sPodName` to isolate one replica instantly.

## Simulate locally (PowerShell)

```powershell
$env:WEBSITE_SITE_NAME = "order-api"
$env:REGION_NAME       = "East US"
$env:WEBSITE_SLOT_NAME = "staging"
dotnet run
```

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | 1.0.7 |

## Release notes

### v1.0.0 (compatible with Core 1.0.5)
- No code changes — dependency updated to SinkSharp.Core 1.0.5

### v1.0.0
- Reads Azure env vars once at startup — zero cost per log event
- App Service / Functions: SiteName, Slot, Region, ResourceGroup
- AKS / Container Apps: PodName, Namespace
- Missing vars silently omitted — safe to use locally

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 🧪 Samples | [https://github.com/SinkSharp/SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
