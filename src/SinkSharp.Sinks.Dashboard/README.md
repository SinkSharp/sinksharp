# SinkSharp.Sinks.Dashboard _(preview)_

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Embedded real-time log dashboard for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).
Mounts on your existing ASP.NET Core app — **same host, same port**.
Free alternative to Seq ($500/yr).

> **Preview** — API stable, minor additions possible before v1.0 stable.

---

## How the dashboard works

Understanding the architecture helps you choose the right setup.

### Core components

```
Your app (caller thread)
    │
    ▼
SinkSharp async queue  ← fire-and-forget, caller never blocks
    │
    ▼
Background drainer
    ├──→ ColoredConsoleSink  (writes to console)
    ├──→ RollingFileSink     (writes to JSONL file)
    └──→ DashboardSink       (writes to in-memory circular buffer)
                │
                ▼
        LogBuffer  (500 events, circular — oldest dropped when full)
                │
                ▼ SignalR WebSocket — each event broadcast live
                │
                ▼
        Browser dashboard
```

### What you see when you open the dashboard

1. **Immediate buffer replay** — the last 500 events from the connected pod are sent the moment you connect. You see recent history without waiting.
2. **Live stream** — every new log event is pushed in real time via SignalR WebSocket.
3. **Queue stats** — the `/stats` endpoint returns queue depth (pending / processed / dropped) polled every 2 seconds.

### What the dashboard does NOT do

- It does **not** store logs persistently — buffer is in-memory, pod restart clears it.
- It does **not** replace your file sink for historical analysis. Use `RollingFileSink` alongside it.
- It does **not** show events from before the buffer window (beyond the last 500 events).

---

## Which registration method to use?

| Deployment | Method | Extra package |
|---|---|---|
| Local development | `AddSinkSharpDashboard()` | None |
| Single pod / single container | `AddSinkSharpDashboard()` | None |
| Docker Compose (one instance) | `AddSinkSharpDashboard()` | None |
| Kubernetes with 2+ replicas | `AddSinkSharpDashboardRedis()` | `Microsoft.AspNetCore.SignalR.StackExchangeRedis` |
| Azure App Service with scaling | `AddSinkSharpDashboardRedis()` | Same |
| Any multi-instance deployment | `AddSinkSharpDashboardRedis()` | Same |

Both methods register the same `/hub`, `/stats`, and dashboard UI endpoints.
Only the SignalR transport differs — in-memory vs Redis backplane.

---

## Option 1 — Single pod / local dev / Worker / Console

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

// Single pod — in-memory SignalR, no extra packages
builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://localhost:5001/sinksharp/dashboard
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

### With path prefix (UsePathBase / reverse proxy / Kubernetes ingress)

```csharp
// No extra config needed.
// Dashboard JS derives hub and stats URLs from window.location.pathname at runtime.
app.UsePathBase("/labor");
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://your-domain.com/labor/sinksharp/dashboard  ✅
```

### What you see — single pod

```
Browser opens dashboard
       ↓
Connects to the one pod
       ↓
  Immediate: last 500 events replayed (buffer replay)
       ↓
  Then live: new events pushed as they happen (SignalR WebSocket)
```

---

## Option 2 — Multi-pod / Kubernetes replicas

### The problem without Redis

When running 2+ replicas, each pod has its own in-memory log buffer.
The load balancer sends your browser to whichever pod it picks:

```
Browser ──→ Load Balancer ──→ Pod A  (you see Pod A's logs only)
                         ──→ Pod B  (invisible — has its own logs)
```

On refresh the load balancer may send you to Pod B — you now see Pod B's history and
Pod A's live events stop arriving. This also causes the SignalR
**"No Connection with that ID"** error — negotiate hits Pod A, WebSocket connects to Pod B,
which has no record of that connection ID.

### The fix — Redis backplane

```
Pod A → DashboardSink → LogHub → Redis pub/sub channel ─┐
                                                         ├──→ Browser (ALL pods)
Pod B → DashboardSink → LogHub → Redis pub/sub channel ─┘
```

**How it works step by step:**

1. Browser opens dashboard — load balancer sends it to Pod A.
2. Pod A replays its **last 500 events** from its local buffer.
3. Pod A and Pod B both **publish every new log event** to the Redis pub/sub channel.
4. Pod A subscribes and **receives Pod B's events** — both streams merge.
5. Browser receives a **unified live stream from all pods** — no sticky sessions needed.

**What Redis stores:** Nothing permanently. Redis pub/sub is fire-and-forget broadcast.
Published → received by subscribers → gone. **Zero memory growth from log events.**

**Historical events from other pods before you connected:** Not available via the dashboard.
Pod A replays its own 500-event buffer. Pod B's history lives in the file sink — use
`RollingFileSink` alongside the dashboard for full historical access.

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
// You can reuse your existing Redis — SinkSharp uses its own channel prefix
// and will NOT interfere with session cache, distributed cache, or rate limiting
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(
        builder.Configuration["Redis:ConnectionString"],
        options => options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");  // unchanged
```

### What you see — with Redis

| | Single pod (no Redis) | Multi-pod (with Redis) |
|---|---|---|
| On connect | Last 500 from connected pod | Last 500 from connected pod |
| Live stream | Connected pod only | ALL pods merged ✅ |
| Other pods visible | No | Yes ✅ |
| History from other pods | No | Use file sink |
| Sticky sessions needed | Yes (ingress cookie affinity) | No ✅ |
| Existing Redis affected | — | Never — isolated channel prefix ✅ |
| Redis memory growth | — | Zero — pub/sub, not stored ✅ |

### Multiple SinkSharp apps on the same Redis

Give each app a unique `channelPrefix` — streams stay completely isolated:

```csharp
// Labor API pods
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(redisConn,
        o => o.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("LaborApi.SinkSharp")));

// Asset API pods
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(redisConn,
        o => o.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("AssetApi.SinkSharp")));
```

---

## Dashboard features

- ⚡ Real-time event stream via SignalR WebSocket
- 🕑 Buffer replay — last 500 events shown immediately on connect
- 🔍 Filter by level — All / Info / Warn / Error / Debug
- 🔎 Full-text search by message or service name
- 🔗 Click correlation ID to trace a complete request across services
- 📋 Property detail pane — full structured properties and stack traces
- 📊 Queue stats — pending / processed / dropped (polled every 2 seconds)
- 🛡️ PII masked values displayed correctly
- 🌐 Works at any path prefix — `UsePathBase()`, reverse proxy, Kubernetes ingress
- ⏸️ Pause / resume live stream

---

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | 1.0.3 |
| Microsoft.AspNetCore.SignalR | ASP.NET Core framework |
| Microsoft.AspNetCore.SignalR.StackExchangeRedis | Optional — multi-pod only |

---

## Release notes

### v1.0.4-preview
- Changed: `AddSinkSharpDashboardRedis()` accepts `Action<ISignalRServerBuilder>` — keeps Redis as a true optional dependency
- Added: `SinkSharp.MultiPodSample` — both options with step-by-step comments

### v1.0.3-preview
- Added: `AddSinkSharpDashboardRedis()` — Redis backplane for multi-pod
- Fixed: Hub/stats URLs derived from `window.location.pathname` — works with `UsePathBase()`

### v1.0.2-preview
- Fixed: PathBase not included in server-side path injection

### v1.0.1-preview
- Fixed: SignalR event name, LevelShort, SetQueue wiring, stats for Worker apps

### v1.0.0-preview
- Initial release

---

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
