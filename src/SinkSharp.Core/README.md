# SinkSharp.Core

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)
[![NuGet Downloads](https://img.shields.io/nuget/dt/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

High-performance structured logging for .NET 9. Drop-in `ILogger<T>` replacement with a **striped async channel queue**, MessageTemplate caching, object pooling, PII masking, and correlation ID auto-propagation.

## Performance

| Metric | SinkSharp | Serilog | Difference |
|---|---|---|---|
| Hot path latency | **~500 ns** | ~2,810 ns | 4.2× faster |
| Allocation (0 props) | **92 B** | 161 B | 43% less |
| Lock contentions (32 threads) | **1.3** | 979 | 891× less |
| E2E drain — 32 producers | **31 ms** | — | 0 dropped |

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Console
dotnet add package SinkSharp.Sinks.File
```

## Quick start — Console / Worker

```csharp
var builder = SinkSharpBuilder
    .Create()
    .MinimumLevel(LogLevel.Information)
    .WithCorrelationId()
    .WithEnvironment("MyApp", "Production")
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new RollingFileSink("logs", "MyApp"));

var logger = builder.BuildLogger("MyApp.OrderService");
logger.Log(LogLevel.Information, "Order {Id} placed by {UserId}", orderId, userId);
```

## Quick start — ASP.NET Core

```csharp
// Without health check
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .MinimumLevelFor("Microsoft", LogLevel.Warning)
    .WithCorrelationId()
    .WithEnvironment(appName, env)
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new RollingFileSink("logs", appName)));

// With health check → GET /health
builder.Services.AddSinkSharpWithHealth(options => options ...);
app.MapHealthChecks("/health");
```

## Per-category log levels

```csharp
.MinimumLevel(LogLevel.Debug)
.MinimumLevelFor("Microsoft",  LogLevel.Warning)
.MinimumLevelFor("System.Net", LogLevel.Error)
```

## PII masking

```csharp
.WithPiiMasking()
// "Contact john@example.com"    → "Contact ***@***.***"
// "Card 4111-1111-1111-1111"    → "Card ****-****-****-****"
// "SSN 123-45-6789"             → "SSN ***-**-****"
```

## Dependencies

| Package | Version |
|---|---|
| Microsoft.Extensions.Logging.Abstractions | 9.0.0 |
| Microsoft.Extensions.Hosting.Abstractions | 9.0.0 |
| Microsoft.Extensions.DependencyInjection.Abstractions | 9.0.0 |
| Microsoft.Extensions.Diagnostics.HealthChecks | 9.0.0 |
| System.Threading.Channels | 9.0.0 |

## Release notes

### v1.0.2
- Fixed email regex: `[A-Z|a-z]` → `[A-Za-z]` in `PiiMaskingEnricher`
- `CorrelationId` captured on caller thread — correctly visible on drainer thread
- `PendingCount` uses safe counter arithmetic — `ChannelReader.Count` throws on striped channels

### v1.0.0
- Striped async channel queue — one channel per CPU core, 891× less lock contention vs Serilog at 32 threads
- MessageTemplate caching — zero parse cost after first call per unique template
- LogEvent object pool — 43% less allocation at 0 properties
- Built-in PII masking (email, credit card, SSN, phone)
- Correlation ID auto-propagation via AsyncLocal — captured on caller thread, not drainer thread
- Per-category minimum level overrides
- MEL `ILogger<T>` compatible — no application code changes needed
- ASP.NET Core DI integration with graceful shutdown drain
- Built-in health check (Healthy / Degraded / Unhealthy)

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [SinkSharp.Core](https://www.nuget.org/packages/SinkSharp.Core) |
| 🧪 Samples | [https://github.com/SinkSharp/SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
