# SinkSharp.Sinks.Dashboard

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)
[![NuGet Downloads](https://img.shields.io/nuget/dt/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Embedded real-time log dashboard for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core).
Mounts on your existing ASP.NET Core app — **same host, same port, no extra server**.
Free alternative to Seq ($500/yr). Preview.

---

## How the dashboard works

```
Your app (caller thread)
    │
    ▼ async queue — caller never blocks
Background drainer → DashboardSink → LogBuffer (500 events, circular)
                                            │
                                            ▼ SignalR WebSocket
                                     Browser dashboard
                              (buffer replay on connect + live stream)
```

**On connect:** last 500 events replayed immediately.
**Then live:** every new event pushed in real time via WebSocket.
**Stats:** `/stats` endpoint polled every 2s — pending / processed / dropped.

The dashboard page **always loads** regardless of auth mode — no 401, no redirect.
Without a valid token the page opens but shows no log events (CubeJS security-context pattern).

---

## Quick install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Dashboard --prerelease
```

---

## Which setup to use?

| Deployment | Registration | Extra package |
|---|---|---|
| Local dev / single pod / Docker | `AddSinkSharpDashboard()` | None |
| Kubernetes 2+ replicas / Azure scaling | `AddSinkSharpDashboardRedis()` | `Microsoft.AspNetCore.SignalR.StackExchangeRedis` |

---

## Option 1 — Single pod (Web API / Minimal API)

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new RollingFileSink("logs/app.jsonl")));

builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://localhost:5001/sinksharp/dashboard
```

## Option 2 — Worker Service / Console App

```csharp
var builder = SinkSharpBuilder.Create()
    .WithDashboard(out var dashSink)
    .WriteTo(new ColoredConsoleSink());

var logger    = builder.BuildLogger("MyApp");
var dashboard = new DashboardServer(dashSink, port: 5341, queue: builder.GetQueue());
await dashboard.StartAsync();
// → http://localhost:5341
```

## Option 3 — Multi-pod / Kubernetes (Redis backplane)

Each pod has its own in-memory buffer. Without a backplane, the load balancer routes your
browser to one pod and the other pods are invisible. Add Redis to merge all pod streams.

```bash
dotnet add package Microsoft.AspNetCore.SignalR.StackExchangeRedis
```

```csharp
// Replace AddSinkSharpDashboard() with AddSinkSharpDashboardRedis()
// Safe to reuse your existing Redis — SinkSharp uses its own channel prefix,
// never interfering with cache, session, or rate limiting.
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(
        builder.Configuration["Redis:ConnectionString"],
        options => options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));

app.UseSinkSharpDashboard("/sinksharp/dashboard"); // unchanged
```

**Multiple apps on the same Redis:** use a unique `channelPrefix` per app — streams are fully isolated.

**Redis stores nothing** — pub/sub is fire-and-forget, zero memory growth from log events.

---

## Path prefix / reverse proxy / Kubernetes ingress

No extra configuration needed. Dashboard JS derives hub and stats URLs from
`window.location.pathname` at runtime — works at any path automatically.

```csharp
app.UsePathBase("/labor");
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://your-domain.com/labor/sinksharp/dashboard  ✅
```

---

## Authentication

The dashboard page always loads. Auth is enforced on the SignalR hub and stats endpoint only.

```csharp
// No auth — default (local dev, internal tools)
app.UseSinkSharpDashboard("/sinksharp/dashboard");

// Bearer JWT — user pastes JWT in the browser token bar
// ASP.NET validates it — supports any policy, claim, or custom PermissionAttribute
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireAuthorization());

// Named policy — define your rules in AddAuthorization()
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireAuthorization("AdminOnly"));

// Role check — no named policy needed
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireRole("Admin", "DevOps"));

// Shared token — simple password, no auth middleware needed
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.UseToken(builder.Configuration["Dashboard:Token"]));

// IP allowlist — no user auth
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.AllowFrom("10.0.0.0/8", "192.168.0.0/16"));

// Basic auth — browser native prompt
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.UseBasicAuth("admin", "secret123"));

// Full control — any ASP.NET endpoint config
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.ConfigureEndpoints(ep => ep.RequireRateLimiting("fixed")));
```

### Custom authorization (PermissionAttribute)

If your app uses a custom `AuthorizeAttribute` like `[Permission(Resource, Action)]`,
define a named policy that maps to your permission claims:

```csharp
// In Program.cs
services.AddAuthorization(o =>
    o.AddPolicy("DashboardAccess", p =>
        p.RequireAssertion(ctx =>
            ctx.User.HasClaim("permission", "dashboard:read"))));

// Then:
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireAuthorization("DashboardAccess"));
```

### Bearer mode — how the browser authenticates

1. User opens the dashboard — page loads (no 401)
2. Token bar appears: "Paste your JWT Bearer token to view logs"
3. User pastes their JWT (from Postman, browser devtools, or login API)
4. Token saved in `sessionStorage` for the browser session
5. SignalR connects via `accessTokenFactory` — ASP.NET JWT middleware validates
6. Valid JWT + policy check → joins log stream
7. JWT expiry detected from `exp` claim — token bar reappears 60s before expiry

---

## Dashboard features

| Feature | Detail |
|---|---|
| Real-time stream | SignalR WebSocket |
| Buffer replay | Last 500 events on connect |
| Level filter | All / Error / Critical / Warning / Info / Debug |
| Service filter | Per-service sidebar with counts |
| Full-text search | Message, service, correlation ID |
| Time filter | All / Last 5m / 30m / 1h |
| Correlation ID | Click to filter all events by correlation ID |
| Properties tab | Structured key/value display, unwraps ASP.NET log objects |
| Stack trace tab | Exception details |
| Copy JSON | Single event export |
| Export | Download visible events as JSON |
| Theme | Dark / light mode toggle |
| Buffer size config | `WithDashboard(out sink, bufferSize: 1000)` |
| PII masking | Masked values shown correctly |
| PathBase / ingress | `window.location.pathname` derivation |
| Pause / resume | Live stream control with pending count |
| Auto-scroll | Locks to latest, re-enables on scroll-to-top |

---

## Release notes

### v1.0.6-preview
- Real project logo in dashboard header
- Theme toggle — dark/light mode (🌙/☀️)
- Time filter — All / 5m / 30m / 1h (client-side)
- Export button — downloads visible events as JSON
- Topbar 3-column grid — auth pills centred, actions never overflow
- Service column widened, message column uses `minmax`
- Properties panel CSS grid — aligned two-column layout
- Dark mode contrast improved
- Fixed: message column blank (wrong field name `renderedMessage` → `message`)
- Fixed: `[object Object]` for HttpMethod — unwraps `{method:"GET"}` pattern
- Fixed: null errors on renderAll / clearAll / filterByCorr / setLevel
- Fixed: Critical shown in Error filter, exact service name matching
- Fixed: auto-scroll re-enables at scroll-top, export memory leak

### v1.0.5-preview
- Added `DashboardOptions` auth system: `RequireAuthorization`, `RequireRole`,
  `UseToken`, `AllowFrom`, `UseBasicAuth`, `ConfigureEndpoints`
- Bearer JWT mode with `accessTokenFactory`, JWT expiry detection and warning
- Hub and stats protected — UI page always loads (CubeJS pattern)
- `DashboardTokenStore` for token mode validation
- `LogBuffer` counter fix — counts reflect current buffer not all-time totals

### v1.0.4-preview
- `AddSinkSharpDashboardRedis()` accepts `Action<ISignalRServerBuilder>`
- `SinkSharp.MultiPodSample` with all auth options commented

### v1.0.3-preview
- `AddSinkSharpDashboardRedis()` — Redis backplane for multi-pod
- Hub/stats URLs derived from `window.location.pathname` — works with `UsePathBase()`

### v1.0.2-preview
- PathBase fix for server-side path injection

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
