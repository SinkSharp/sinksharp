# SinkSharp.Sinks.Dashboard _(preview)_

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Embedded real-time log dashboard for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).
Mounts on your existing ASP.NET Core app — **same host, same port**.
Free alternative to Seq ($500/yr).

> **Preview** — API stable, minor additions possible before v1.0 stable.

---

## Which registration method to use?

| Deployment | Method | Extra package |
|---|---|---|
| Local development | `AddSinkSharpDashboard()` | None |
| Single pod / single container | `AddSinkSharpDashboard()` | None |
| Docker Compose (one instance) | `AddSinkSharpDashboard()` | None |
| Kubernetes 2+ replicas | `AddSinkSharpDashboardRedis()` | `Microsoft.AspNetCore.SignalR.StackExchangeRedis` |
| Azure App Service with scaling | `AddSinkSharpDashboardRedis()` | Same |
| Any multi-instance deployment | `AddSinkSharpDashboardRedis()` | Same |

Both methods register the same `/hub`, `/stats`, and dashboard UI endpoints.
Only the SignalR transport differs — in-memory vs Redis backplane.

---

## Option 1 — Single pod / local dev

### Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Dashboard --prerelease
```

### Web API / Minimal API — same host and port

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink)
    .WriteTo(new ColoredConsoleSink()));

// Single pod — in-memory SignalR transport
builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://localhost:5001/sinksharp/dashboard
// → https://localhost:5001/sinksharp/dashboard/stats
```

### Worker Service / Console App — standalone port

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

### With path prefix (UsePathBase / reverse proxy / Kubernetes)

```csharp
// No extra config needed — dashboard JS derives hub/stats URLs
// from window.location.pathname automatically at runtime
app.UsePathBase("/labor");
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://your-domain.com/labor/sinksharp/dashboard  ✅
```

---

## Option 2 — Multi-pod / Kubernetes replicas

When running more than one replica, each pod has its own in-memory log buffer.
Without a backplane, the browser connects to whichever pod the load balancer picks
and only sees that pod's logs.

Add a **Redis backplane** to merge all pod log streams into one dashboard session.

### How Redis backplane works

```
Pod A → SinkSharp drainer → LogHub → Redis pub/sub ─┐
                                                     ├→ Browser dashboard (sees ALL pods)
Pod B → SinkSharp drainer → LogHub → Redis pub/sub ─┘
```

Every pod publishes its log events to Redis. Any pod that the browser connects to
receives events from ALL pods via Redis subscription — the browser sees a unified
stream regardless of which pod handles the SignalR connection.

### Install

```bash
dotnet add package SinkSharp.Sinks.Dashboard --prerelease
dotnet add package Microsoft.AspNetCore.SignalR.StackExchangeRedis
```

### Configure

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink)
    .WriteTo(new ColoredConsoleSink()));

// Replace AddSinkSharpDashboard() with AddSinkSharpDashboardRedis()
// Pass an Action<ISignalRServerBuilder> — wire Redis inside the lambda
// using AddStackExchangeRedis() from your own project reference
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(
        builder.Configuration["Redis:ConnectionString"],
        options => options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");  // unchanged
```

### Comparison

| | Without Redis | With Redis backplane |
|---|---|---|
| 2 pods, 1 dashboard URL | Shows one pod only | Shows all pods ✅ |
| Sticky sessions needed | Yes — ingress cookie affinity | No ✅ |
| Existing Redis keys affected | — | Never — isolated channel prefix ✅ |
| Extra infrastructure | None | Reuse existing Redis |

### Multiple SinkSharp apps on the same Redis

Give each app a unique `channelPrefix` to keep log streams separate:

```csharp
// Labor API
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(redisConn,
        o => o.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("LaborApi.SinkSharp")));

// Asset API
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(redisConn,
        o => o.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("AssetApi.SinkSharp")));
```

---

## Dashboard features

- ⚡ Real-time event stream via SignalR
- 🔍 Filter by level — All / Info / Warn / Error / Debug
- 🔎 Full-text search by message or service name
- 🔗 Click correlation ID to trace a complete request across services
- 📋 Property detail pane — full structured properties and stack traces
- 📊 Queue stats — pending / processed / dropped
- 🛡️ PII masked values displayed correctly
- 🌐 Works at any path prefix — UsePathBase(), reverse proxy, Kubernetes

---

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | 1.0.2 |
| Microsoft.AspNetCore.SignalR | ASP.NET Core framework |
| Microsoft.AspNetCore.SignalR.StackExchangeRedis | Optional — multi-pod only |

---

## Release notes

### v1.0.3-preview
- Added: `AddSinkSharpDashboardRedis()` — multi-pod support reusing existing Redis instance
- Fixed: Dashboard hub and stats URLs derived from `window.location.pathname` at runtime
  — works correctly with `UsePathBase()`, reverse proxies, Kubernetes path prefixes

### v1.0.2-preview
- Fixed: `__SINKSHARP_PATH__` server-side injection replaced with runtime path derivation
  — fixes 404 on `/stats` and `/hub` when `app.UsePathBase()` is configured

### v1.0.1-preview
- Fixed: SignalR event name `onLog` → `log` (events not showing in dashboard)
- Fixed: `LevelShort` — Warning produced `"War"` instead of `"WRN"` breaking level filter
- Fixed: Hardcoded paths replaced with dynamic placeholder
- Fixed: `SetQueue()` wiring in `UseSinkSharpDashboard()` and `DashboardServer`
- Fixed: `PendingCount` safe counter arithmetic
- Fixed: Dashboard stats showed `0 total` for Worker / Console apps

### v1.0.0-preview
- Middleware mount — same host/port as your API
- Standalone `DashboardServer` for Worker / Console apps
- SignalR real-time stream with buffer replay on connect
- Level filter, full-text search, correlation ID filter
- Queue stats at `/stats` endpoint

---

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
