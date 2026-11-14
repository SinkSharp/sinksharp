# SinkSharp.Enrichers.Azure

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Enrichers.Azure.svg)](https://www.nuget.org/packages/SinkSharp.Enrichers.Azure)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Azure context enricher for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).
Stamps Azure App Service and AKS environment on every log event.
Reads environment variables **once at startup** — zero runtime cost per event.

## Install

```bash
dotnet add package SinkSharp.Core --version 1.0.9
dotnet add package SinkSharp.Enrichers.Azure --version 1.0.0
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WithCorrelationId()
    .WithEnvironment(appName, env)
    .WithAzureContext()    // ← add this; reads env vars at startup, zero per-event cost
    .WriteTo(new ColoredConsoleSink()));
```

No configuration needed. Works on App Service, AKS, Container Apps, and Azure Functions automatically.

## Properties stamped per platform

| Property | Source env var | Platform |
|---|---|---|
| `AzureRegion` | `REGION_NAME` | App Service, Container Apps |
| `AzureResourceGroup` | `WEBSITE_RESOURCE_GROUP` | App Service |
| `AzureSiteName` | `WEBSITE_SITE_NAME` | App Service |
| `AzureSlot` | `WEBSITE_SLOT_NAME` | App Service deployment slots |
| `AzureSubscriptionId` | `WEBSITE_OWNER_NAME` (left of `+`) | App Service |
| `AzureInstanceId` | `WEBSITE_INSTANCE_ID` (first 8 chars) | App Service scale-out |
| `K8sNamespace` | `POD_NAMESPACE` | AKS / Kubernetes |
| `K8sPodName` | `POD_NAME` | AKS / Kubernetes |

Properties are omitted (not stamped) if the corresponding env var is absent — safe to use in any environment.

## AKS / Kubernetes setup

Kubernetes does **not** set `POD_NAME` or `POD_NAMESPACE` automatically.
You must inject them using the **Downward API** in your deployment manifest:

```yaml
# kubernetes/deployment.yaml
spec:
  template:
    spec:
      containers:
        - name: my-api
          image: myregistry.azurecr.io/my-api:latest
          env:
            # Kubernetes fills these from pod metadata at runtime
            - name: POD_NAME
              valueFrom:
                fieldRef:
                  fieldPath: metadata.name
            - name: POD_NAMESPACE
              valueFrom:
                fieldRef:
                  fieldPath: metadata.namespace
            # Set manually — not provided by AKS automatically
            - name: REGION_NAME
              value: "East US"
            - name: WEBSITE_RESOURCE_GROUP
              value: "rg-my-api-prod"
```

After applying this, every log event from every pod will include:

```json
{
  "K8sPodName":        "my-api-7d4f9-xkzp2",
  "K8sNamespace":      "production",
  "AzureRegion":       "East US",
  "AzureResourceGroup":"rg-my-api-prod"
}
```

## Multi-pod debugging

With multiple AKS replicas, every log event shows which exact pod logged it.
Use the SinkSharp dashboard **property filter** (`Props` button) and filter by:

```
Key:   K8sPodName
Value: my-api-7d4f9-xkzp2
```

This instantly isolates all events from one specific replica — useful when one pod
is misbehaving and you need to separate its logs from the healthy pods.

With the Redis backplane (`AddSinkSharpDashboardRedis`), the dashboard merges events
from all pods into a single stream — each event is still tagged with its own `K8sPodName`.

## Simulate locally

### PowerShell

```powershell
$env:WEBSITE_SITE_NAME      = "my-api"
$env:WEBSITE_SLOT_NAME      = "staging"
$env:REGION_NAME            = "East US"
$env:WEBSITE_RESOURCE_GROUP = "rg-my-api-dev"
$env:POD_NAME               = "my-api-7d4f9-xkzp2"
$env:POD_NAMESPACE          = "production"
dotnet run
```

### launchSettings.json

```json
{
  "profiles": {
    "MyApi-AzureSimulated": {
      "commandName": "Project",
      "environmentVariables": {
        "ASPNETCORE_ENVIRONMENT":   "Development",
        "WEBSITE_SITE_NAME":        "my-api",
        "WEBSITE_SLOT_NAME":        "staging",
        "REGION_NAME":              "East US",
        "WEBSITE_RESOURCE_GROUP":   "rg-my-api-dev",
        "WEBSITE_OWNER_NAME":       "abc123def+sub/rg",
        "WEBSITE_INSTANCE_ID":      "0123456789abcdef",
        "POD_NAME":                 "my-api-7d4f9-xkzp2",
        "POD_NAMESPACE":            "production"
      }
    }
  }
}
```

Open the SinkSharp dashboard after running — every log event will show Azure and K8s properties in the Properties tab.

## Why a separate package?

`SinkSharp.Core` has no dependency on Azure SDK or Azure-specific infrastructure.
The enricher lives in its own package so non-Azure projects don't carry unused dependencies.

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.0.9 |

## Release notes

### v1.0.0
- Reads Azure App Service and AKS environment variables once at startup — zero cost per log event
- App Service / Functions: `AzureSiteName`, `AzureSlot`, `AzureRegion`, `AzureResourceGroup`, `AzureSubscriptionId` (left of `+` in `WEBSITE_OWNER_NAME`), `AzureInstanceId` (first 8 chars of `WEBSITE_INSTANCE_ID`)
- AKS / Kubernetes: `K8sPodName` (from `POD_NAME`), `K8sNamespace` (from `POD_NAMESPACE`) — requires Downward API in deployment manifest
- Missing env vars silently omitted — safe to use locally and in non-Azure environments

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
