# SinkSharp.Sinks.File

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.File.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.File)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Rolling daily JSONL file sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core). Compact Log Event Format (CLEF) compatible.

## Install

> **v1.0.2** — documentation update; compatible with SinkSharp.Core 1.0.8. No breaking changes from 1.0.1.

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.File --version 1.0.2
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new RollingFileSink("logs", "MyApp"), LogLevel.Warning)  // per-sink minimum level);
// Creates: logs/MyApp-2026-10-08.jsonl
```

## Features

- Rolls at midnight UTC — one clean file per day
- Every write flushed immediately to disk (fixed in v1.0.1)
- Error / Critical events also flush on a separate fast path
- Pre-sized property dictionary — zero resize per event
- Cached `JsonSerializerOptions` — zero allocation overhead per serialisation

## Output format (JSONL / CLEF)

```json
{"@t":"2026-10-08T10:30:00.000Z","@l":"Information","@m":"Order 42 placed","orderId":42,"correlationId":"a1b2c3","environment":"Production"}
```

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | 1.0.6 |
| System.Text.Json | 9.0.0 |

## Release notes

### v1.0.1
- Log events now appear on disk immediately — every write is flushed; no more waiting for Error/Critical or app stop

### v1.0.0
- No code changes — dependency updated to SinkSharp.Core 1.0.5
- Gains per-sink minimum level support via `WriteTo(new RollingFileSink("logs", "MyApp"), minLevel: LogLevel.Warning)`

### v1.0.0
- Rolling daily JSONL output
- Every write flushed immediately to disk
- Cached JsonSerializerOptions — zero overhead per event
- Pre-sized property dictionary

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 🧪 Samples | [https://github.com/SinkSharp/SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
