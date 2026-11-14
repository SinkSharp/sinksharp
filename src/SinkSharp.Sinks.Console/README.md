# SinkSharp.Sinks.Console

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Console.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Console)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Coloured console sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9.

## Install

```bash
dotnet add package SinkSharp.Core --version 1.0.9
dotnet add package SinkSharp.Sinks.Console --version 1.0.1
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink(), LogLevel.Debug));  // per-sink minimum level
```

## Parameters

```csharp
new ColoredConsoleSink(
    showFullCategory: false,   // true  = full namespace (e.g. MyApp.Services.OrderService)
                               //         like Serilog {SourceContext}
                               // false = short name only (e.g. OrderService) — default
    showSourceContext: false)  // true  = include full category in the properties line
                               // false = omit from properties line — default
```

### Example — showFullCategory: true

```
19:42:01.263  INF  MyApp.Services.OrderService       Order 1001 placed by user 42
19:42:01.271  WRN  MyApp.Infrastructure.Cache        Cache miss for key order:1001
```

### Example — showFullCategory: false (default)

```
19:42:01.263  INF  OrderService   Order 1001 placed by user 42
19:42:01.271  WRN  Cache          Cache miss for key order:1001
```

## Log level colours

| Level | Colour |
|---|---|
| Trace | Dark grey |
| Debug | Grey |
| Information | Default terminal colour |
| Warning | Yellow |
| Error | Red |
| Critical | Dark red (background) |

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.0.9 |

## Release notes

### v1.0.1
- Added `showFullCategory` parameter — show full namespace like Serilog `{SourceContext}`
- Added `showSourceContext` parameter — include full category in properties line
- Gains per-sink minimum level support via `WriteTo(new ColoredConsoleSink(), minLevel: LogLevel.Warning)`

### v1.0.0
- ANSI colour output for all log levels
- Writes on background drainer thread — zero caller-thread blocking

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
