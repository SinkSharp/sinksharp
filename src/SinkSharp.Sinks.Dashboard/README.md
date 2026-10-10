# SinkSharp.Sinks.Dashboard _(preview)_

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Embedded real-time log dashboard for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).
Mounts on your existing ASP.NET Core app — **same host, same port**.
Free alternative to Seq ($500/yr).

> **Preview** — API stable, minor additions possible before v1.0 stable.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Dashboard
```

## Web API / Minimal API — same host and port

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink)
    .WriteTo(new ColoredConsoleSink()));

builder.Services.AddSinkSharpDashboard(dashSink);
var app = builder.Build();

app.UseSinkSharpDashboard("/sinksharp/dashboard");
// ↓
// https://localhost:5001/sinksharp/dashboard        live log stream
// https://localhost:5001/sinksharp/dashboard/stats  JSON queue stats
```

## Worker Service / Console App — own port

```csharp
var builder = SinkSharpBuilder.Create()
    .WithDashboard(out var dashSink)
    .WriteTo(new ColoredConsoleSink());

var logger    = builder.BuildLogger("MyApp");
var dashboard = new DashboardServer(dashSink, port: 5341,
                    queue: builder.GetQueue());
await dashboard.StartAsync();
// → http://localhost:5341
```

## Dashboard features

- ⚡ Real-time event stream via SignalR
- 🔍 Filter by level — All / Info / Warn / Error / Debug
- 🔎 Full-text search by message or service name
- 🔗 Click correlation ID to trace a complete request
- 📋 Structured property detail pane with full stack traces
- 📊 Queue stats — pending / processed / dropped
- 🛡️ PII masked values shown correctly

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | 1.0.0 |
| Microsoft.AspNetCore.SignalR | (framework reference) |

## Release notes

### v1.0.0-preview
- Middleware mount — same host/port as your API
- Standalone `DashboardServer` for Worker / Console apps
- SignalR real-time stream with buffer replay on connect
- Level filter, full-text search, correlation ID filter
- Queue stats at `/stats` endpoint
- Fixed: SignalR event name (`log` not `onLog`)
- Fixed: `PendingCount` uses safe counter math

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 🧪 Samples | [https://github.com/SinkSharp/Samples](https://github.com/SinkSharp/Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
