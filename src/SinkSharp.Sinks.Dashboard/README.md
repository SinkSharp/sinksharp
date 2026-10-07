# SinkSharp.Sinks.Dashboard

Embedded real-time log dashboard for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core). Free alternative to Seq ($500/yr).

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Dashboard
```

## Web API / Minimal API — same host and port

```csharp
// Same port as your API — like Swagger UI
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink)
    .WriteTo(new ColoredConsoleSink()));

builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://localhost:5001/sinksharp/dashboard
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

## Features
- Real-time event stream via SignalR
- Filter by level (All / Info / Warn / Error / Debug)
- Full-text search
- Click correlation ID to trace a request
- Structured properties detail pane
- Queue stats (pending / processed / dropped)

> **Preview** — API may change in minor versions.

[GitHub](https://github.com/prabhu/sinksharp) · MIT licence
