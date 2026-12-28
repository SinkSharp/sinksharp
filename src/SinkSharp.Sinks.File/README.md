# SinkSharp.Sinks.File

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.File.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.File)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Rolling daily JSONL file sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core). Compact Log Event Format (CLEF) compatible.

## Install

> **v1.0.3** — works in Native AOT–published apps, with no change to the output format.

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.File --version 1.0.3
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new RollingFileSink("logs", "MyApp"), LogLevel.Warning));  // per-sink minimum level
// Creates: logs/MyApp-2026-10-27.jsonl
```

## Parameters

```csharp
new RollingFileSink(
    directory: "logs",       // folder to write files into (created if absent)
    appName:   "MyApp",      // prefix used in the file name: MyApp-yyyy-MM-dd.jsonl
    flushOnEachWrite: true)  // default true — each event flushed immediately to disk
```

## Output format (JSONL / CLEF)

Each line is a valid JSON object. Compatible with Seq, Grafana Loki, Elasticsearch, and any CLEF reader.

```json
{"@t":"2026-10-27T15:32:01.234Z","@mt":"Order {OrderId} placed by {Customer}","@l":"Information","OrderId":42,"Customer":"alice","CorrelationId":"abc123","AppName":"MyApp","Environment":"Production"}
{"@t":"2026-10-27T15:32:02.891Z","@mt":"Payment failed for order {OrderId}","@l":"Error","OrderId":42,"@x":"System.Exception: Gateway timeout\n  at MyApp.Payments...","CorrelationId":"abc123"}
```

Fields used:

| Field | Meaning |
|---|---|
| `@t` | Timestamp (ISO 8601 UTC) |
| `@mt` | Message template |
| `@l` | Log level |
| `@x` | Exception stack trace (only when exception present) |
| All other fields | Structured properties stamped by enrichers |

## Features

- Rolls at midnight UTC — one clean file per day, named `AppName-yyyy-MM-dd.jsonl`
- Every write flushed immediately to disk for durability
- Error / Critical events also flush on a separate fast path
- Pre-sized property dictionary — zero resize per event
- Cached `JsonSerializerOptions` — zero allocation overhead per serialisation
- CLEF-compatible format — works with Seq, Grafana Loki, Elasticsearch, and any CLEF reader
- Background drainer thread — caller never blocks on file I/O

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.0.9 |
| System.Text.Json | via framework (≥ 9.0) |

## Release notes

### v1.0.3
- Works in Native AOT–published apps — the JSON writer no longer needs reflection
- Output format is unchanged

### v1.0.2
- Documentation update; compatible with SinkSharp.Core 1.0.9. No functional changes from 1.0.1.
- Gains per-sink minimum level support via `WriteTo(new RollingFileSink("logs", "MyApp"), minLevel: LogLevel.Warning)`

### v1.0.1
- Every write is flushed, so log events appear on disk immediately

### v1.0.0
- Rolling daily JSONL output — one file per day named `AppName-yyyy-MM-dd.jsonl`
- Every write flushed immediately to disk
- Cached `JsonSerializerOptions` — zero overhead per event
- Pre-sized property dictionary
- Background drainer — zero caller-thread blocking

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
