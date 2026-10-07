# SinkSharp.Sinks.File

Rolling daily JSONL file sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core). Compact Log Event Format (CLEF) compatible.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.File
```

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new RollingFileSink("logs", "MyApp")));
// Creates: logs/MyApp-2026-10-07.jsonl
```

- Rolls at midnight (UTC)
- Error/Critical events flush immediately
- Info/Debug/Warning buffered for throughput
- Pre-sized dictionary — zero resize per event

[GitHub](https://github.com/prabhu/sinksharp) · MIT licence
