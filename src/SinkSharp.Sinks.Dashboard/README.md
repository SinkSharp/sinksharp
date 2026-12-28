# SinkSharp.Sinks.Dashboard

Real-time log dashboard for ASP.NET Core — free, included with SinkSharp, no separate licence required.
Mounts on your existing app at the same host and port. No extra process, no extra port.
Add [SinkSharp.Sinks.Dashboard.Redis](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard.Redis) for history shared across pods and preserved across restarts.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)

---

## Installation

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Dashboard --version 1.1.1
```

---

## Setup

### Web API / Minimal API (same host, same port)

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink, minLevel: LogLevel.Information)  // UI: no debug noise
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs", "MyApp"),  LogLevel.Warning));

builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharp();                                   // correlation middleware
app.UseSinkSharpDashboard("/sinksharp/dashboard");    // mounts on existing host/port
// → https://localhost:5001/sinksharp/dashboard
```

### Worker Service / Console App (standalone port)

```csharp
var builder = SinkSharpBuilder.Create()
    .WithDashboard(out var dashSink)
    .WriteTo(new ColoredConsoleSink());

var logger    = builder.BuildLogger("MyApp");
var dashboard = new DashboardServer(dashSink, port: 5341, queue: builder.GetQueue());
await dashboard.StartAsync();
// → http://localhost:5341
```

### Multi-pod / Kubernetes (Redis backplane)

```bash
dotnet add package Microsoft.AspNetCore.SignalR.StackExchangeRedis
```

```csharp
// Replace AddSinkSharpDashboard() with:
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(
        builder.Configuration["Redis:ConnectionString"],
        options => options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));

app.UseSinkSharpDashboard("/sinksharp/dashboard");
```

Merges log streams from all replicas into one dashboard view — no sticky sessions needed.
Safe to reuse your existing Redis: session cache, distributed cache, and rate limiting
use different key patterns than the SignalR backplane. If other SignalR apps share the
same Redis instance, give each its own `ChannelPrefix` (shown above) so their backplanes
don't collide — that's a standard SignalR setting, not something SinkSharp configures
for you.

### Persistent, shared history (Redis Streams) — optional

The backplane merges the **live** stream across pods. Add the `SinkSharp.Sinks.Dashboard.Redis` package to share **history** across pods as well, and to keep it across restarts and deployments:

```bash
dotnet add package SinkSharp.Sinks.Dashboard.Redis
```

```csharp
var redis = builder.Configuration["Redis:ConnectionString"];

builder.Services.AddSinkSharpDashboardRedis(dashSink,
    signalR => signalR.AddStackExchangeRedis(redis),
    streams => { streams.ConnectionString = redis; streams.RetentionDays = 7; });
```

A browser opening the dashboard on any pod is then replayed the recent events of all pods, and **Load older** pages further back. See the [package README](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard.Redis) for retention and sizing.

| Setup | History on connect | After a restart | Requires |
|---|---|---|---|
| `AddSinkSharpDashboard` | This instance's recent events | Starts fresh | — |
| `AddSinkSharpDashboardRedis` | This pod's recent events, live stream from every pod | Starts fresh | Redis |
| `+ Redis Streams` | Recent events from every pod | Preserved | Redis 5.0+ |

### A focused view of your application

The dashboard is for your application's events. Below Warning it leaves out its own traffic: request logs for its endpoints, and the SignalR, WebSocket and Kestrel connection logs that carry it. Warnings and errors always appear, and every other sink receives the full stream. To include that traffic in the dashboard too:

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", o => o.ShowDashboardRequests());
```

### Monitoring and catch-up tuning

Both are optional — the defaults (4 s / 200 events, and nothing wired into health checks) suit most apps.

**Health check**, independent of whether a dashboard tab is open — useful for a Kubernetes liveness/readiness probe or your own monitoring:

```csharp
builder.Services.AddSinkSharpDashboard(dashSink);   // or AddSinkSharpDashboardRedis(...)
builder.Services.AddHealthChecks()
    .AddSinkSharpDashboardHealthCheck();
// ...
app.MapHealthChecks("/health");
```

Reports `Healthy` for the in-memory default (nothing external to reach), or `Healthy`/`Degraded` for a persistent store such as Redis Streams, based on a real round-trip. For the same check without the ASP.NET Core health checks package at all, `GET {dashboard}/health` (or the standalone server's `GET /health`) returns the same thing as JSON, plus `historyTotalWritten`/`historyTotalDropped` — a running count of events the store has written and dropped since the process started (`null` for the in-memory default, which doesn't track it). The same two counts are also on `/stats`. A `historyReachable: true` with `historyTotalDropped` climbing means Redis answers the ping but is losing history anyway — worth watching on its own, not just the boolean.

> Scope: this checks the history store (Redis Streams) only. If you also pass `configureSignalR` to `AddSinkSharpDashboardRedis`, that backplane is a separate Redis connection owned by ASP.NET Core SignalR itself — there's no public hook to ping it directly, so it isn't part of this check.

**Catch-up polling** — how often, and how much, an open dashboard pulls over plain HTTP while it cannot receive events live (the backplane or history store is temporarily unreachable):

```csharp
// Web API / Minimal API
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.ConfigureCatchUpPolling(intervalMs: 3000, count: 100));

// Worker Service / Console App
var dashboard = new DashboardServer(dashSink, port: 5341, queue: builder.GetQueue())
{
    CatchUpIntervalMs = 3000,
    CatchUpCount      = 100,
};
await dashboard.StartAsync();
```

---

## Authentication

The dashboard page always loads — authentication protects the hub and stats endpoints only.

### No auth (default)

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard");
```

### Bearer JWT

Integrates with your existing `AddAuthentication()` / `AddJwtBearer()` setup.

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireAuthorization());
```

The dashboard shows a JWT input bar. Paste your token — events stream immediately.
Token expiry is decoded from the `exp` claim and a refresh bar appears 60 s before expiry.
Live logs update without a page refresh when you paste a new token.

### Named policy

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireAuthorization("AdminOnly"));
```

### Role check

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.RequireRole("Admin", "DevOps"));
```

### Shared token (no AddAuthentication needed)

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.UseToken(builder.Configuration["Dashboard:Token"]));
```

Store the token in app settings or an environment variable — never in source code.

### IP allowlist

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.AllowFrom("10.0.0.0/8", "192.168.0.0/16", "172.16.0.0/12"));
```

### HTTP Basic auth

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.UseBasicAuth("admin", "your-password"));
```

### Full control

```csharp
app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    opts.ConfigureEndpoints(ep => {
        ep.RequireRateLimiting("fixed");
        ep.RequireCors("DashboardPolicy");
    }));
```

### Auth modes at a glance

| Mode | Method | Needs AddAuthentication? | Best for |
|---|---|---|---|
| None | default | No | Local dev, VPN-protected tools |
| Bearer JWT | `RequireAuthorization()` | Yes | Production apps with JWT auth |
| Named policy | `RequireAuthorization("Policy")` | Yes | Custom permissions / roles |
| Shared token | `UseToken()` | No | Staging, internal tools |
| IP allowlist | `AllowFrom()` | No | Office / VPN IP ranges |
| Basic auth | `UseBasicAuth()` | No | Simple browser prompt |
| Custom | `ConfigureEndpoints()` | Optional | Rate limiting, CORS, custom middleware |

---

## Dashboard features

| Feature | Version |
|---|---|
| Real-time SignalR event stream | v1.0.0 |
| Buffer replay — last 500 events on connect | v1.0.0 |
| Level filter (All / Error / Critical / Warning / Info / Debug) | v1.0.0 |
| Full-text search by message, service, or correlation ID | v1.0.0 |
| Click correlation ID to trace a complete request | v1.0.0 |
| Properties tab with structured key/value display | v1.0.0 |
| Stack trace tab for exceptions | v1.0.0 |
| Time filter — All / last 5m / 30m / 1h | v1.0.0 |
| Dark / light theme toggle | v1.0.0 |
| Bearer JWT auth, shared token, IP allowlist, Basic auth, named policy | v1.0.0 |
| Queue stats — pending / processed / dropped | v1.0.0 |
| Copy correlation ID to clipboard — ⧉ button in detail panel | v1.0.1 |
| Shareable URL with active filters — encoded in URL hash | v1.0.1 |
| Regex search toggle — `.*` button switches plain text / RegExp | v1.0.1 |
| Buffer capacity in stats bar — reads actual configured capacity | v1.0.1 |
| CSV export alongside JSON | v1.0.1 |
| Reconnect indicator — shows `Reconnecting (attempt N)…` in topbar | v1.0.1 |
| JWT expiry warning — token bar reappears 60 s before expiry | v1.0.1 |
| **Property filter panel** — filter by any structured property key/value | **v1.0.5** |
| **Log event bookmarking / pinning** — sticky Pinned section, max 10 pins | **v1.0.5** |
| **★ Only toolbar button** — show only pinned in main log list | **v1.0.5** |
| **⊞ Pinned toolbar button** — full-screen pinned view, auto-closes on last unpin | **v1.0.5** |
| **Load older** — page back through history; level, search and correlation filters applied on the server | **v1.1.0** |
| **Pluggable history store** — in-memory by default, Redis Streams with `SinkSharp.Sinks.Dashboard.Redis` | **v1.1.0** |
| **History endpoint** — `GET {dashboard}/history` with paging and filters | **v1.1.0** |
| **Chronological list** — events ordered by timestamp across pods | **v1.1.0** |
| **Focused view** — the dashboard's own traffic kept out of the list; `ShowDashboardRequests()` to include it | **v1.1.0** |
| **Self-healing connection** — automatic recovery with back-off; the pod's recent events always available | **v1.1.0** |
| **Auto-catch-up while degraded** — new events still appear without a manual refresh when the backplane or history store is temporarily unreachable | **v1.1.0** |
| **Token mode covers the live stream, stats and history** | **v1.1.0** |
| **Health endpoint** — `GET {dashboard}/health`, plus `AddSinkSharpDashboardHealthCheck()` for ASP.NET Core health checks | **v1.1.0** |
| Footer's Core version always matches the Core package actually installed, even across independent Core releases | **v1.1.1** |
| **Insights panel** — events-by-level donut and events-by-service breakdown, click-to-filter | **v1.2.0** |
| **Saved views** — built-in presets plus your own saved filter combinations | **v1.2.0** |
| **Browser alert rule** — threshold-based browser notification on the live event stream | **v1.2.0** |
| **Custom time range** — explicit From/To picker alongside the quick-filter buttons | **v1.2.0** |
| **Show context** — jump from any event to its chronological neighbors | **v1.2.0** |
| Bookmark/pin uses one consistent star (☆/★) convention everywhere | **v1.2.0** |

---

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.0.10 |
| Microsoft.AspNetCore.SignalR | via framework |

---

## Release notes

### v1.2.0
- **Insights panel** — `📊 Insights` toolbar button opens an events-by-level donut and an events-by-service breakdown, both computed from the in-memory buffer and click-to-filter, following the active theme
- **Saved views** — `👁 Views` toolbar button: 3 built-in presets (Errors only, Critical only, Last 5 minutes) plus your own saved filter combinations, stored in the browser
- **Browser alert rule** — `🔔 Alerts` toolbar button: set a threshold (e.g. 5 errors in 5 minutes) and get a browser notification while the tab is open, evaluated against genuinely new live events. Independent of `SinkSharp.Alerting` — wire that package's `AlertRule`/`AlertingSink` into your app's code for Slack/Teams delivery
- **Custom time range** — a `Range…` popover next to the quick-filter buttons for an explicit From/To window
- **Show context** — a button in the event detail panel jumps to the 5 chronological neighbors before/after the selected event, ignoring active filters
- Bookmark/pin now uses one consistent star convention (☆ unpinned, ★ pinned) everywhere it appears

### v1.1.1
- Fixed: the footer's `SinkSharp vX.Y.Z` label was a hardcoded string in Dashboard's own HTML, so it quietly fell out of date whenever Core shipped a new version on its own. It's now read via reflection off the Core assembly Dashboard actually loads at runtime, so it tracks whatever Core version NuGet resolved for your app — nothing to configure, nothing that changes how you install either package.

### v1.1.0
- **Pluggable history store** — `IDashboardHistoryStore`. The in-memory buffer is the default, so existing setups work as they are. `SinkSharp.Sinks.Dashboard.Redis` adds Redis Streams for history shared across pods and preserved across restarts.
- **Load older** — a bar under the log list pages older events in from the history store. The active level, search and correlation filters are applied on the server.
- **`GET {dashboard}/history`** — paging endpoint (`cursor`, `count`, `level`, `q`, `corr`, `from`, `to`), protected the same way as the hub and stats.
- **Security: token mode covers the live stream.** `UseToken()` now validates the SignalR connection as well as the stats and history endpoints. Recommended upgrade for everyone using `UseToken()`.
- **Non-blocking live stream** — events are pushed to browsers without holding the logging pipeline, so console, file and OpenTelemetry sinks keep their pace whatever the state of the Redis backplane.
- **Always-available dashboard** — while a Redis backplane or history store is temporarily out of reach, the dashboard shows the pod's own recent events and indicates that the live stream is paused. It reconnects by itself with a gentle back-off (2 s up to 30 s) and catches up.
- **Clean reconnects** — replayed events are de-duplicated and the list stays in time order.
- **Chronological list** — events are ordered by timestamp, including when several pods interleave.
- **Focused view** — below Warning, the dashboard leaves out its own traffic (requests to its endpoints, and SignalR, WebSocket and Kestrel connection logs). Other sinks receive everything. `o.ShowDashboardRequests()` includes it.
- **Event IDs unique across pods and restarts** (`<instance>-<sequence>`), so selection and pins are exact in multi-pod dashboards.
- **Startup line** prints the bound address, e.g. `[SinkSharp Dashboard] -> http://localhost:5001/sinksharp/dashboard`.
- Stats include `historyStore` and `historyPersistent`; the footer shows the active history store, and flags it as unreachable rather than silently repeating the last name it was told.
- **Auto-catch-up** — while the live stream or history store is unreachable, an open dashboard polls `GET {dashboard}/history` on its own (every 4 s by default, up to 200 events per poll) so new events keep appearing without a manual refresh. Tune it with `opts.ConfigureCatchUpPolling(intervalMs, count)` if you ever need to.
- **`GET {dashboard}/health`** — a lightweight check of whether the configured history store is reachable right now, independent of any open dashboard. For wiring the same check into ASP.NET Core's own health checks:
  ```csharp
  builder.Services.AddHealthChecks()
      .AddSinkSharpDashboardHealthCheck();
  // ...
  app.MapHealthChecks("/health");
  ```
- `/stats` and `/health` also report `historyTotalWritten`/`historyTotalDropped` — running counters from the history store (`null` for the in-memory default, real numbers for Redis Streams), so a sustained outage shows up as a climbing drop count, not just a boolean.

### v1.0.5
- **Property filter panel** — `Props` toolbar button opens a panel to filter by any structured property key/value. Dynamic key dropdown built from events in the current buffer. Multiple filters AND-ed with existing level/text/time filters. Filter badges with individual remove.
- **Log event bookmarking / pinning** — 🔖 button per row. Sticky `Pinned` section above log list. Max 10 pins; oldest auto-dropped when limit reached. Cleared on `Clear All` and page refresh.
- **`📌 Only` toolbar button** — filters main log list to pinned events only; non-pinned rows faded to 18% opacity. Auto-disables when last pin is removed.
- **`⊞ Pinned` toolbar button** — full-screen dedicated Pinned view replacing the log list. Sticky header with count, `Unpin all`, `← Back to logs`. Auto-closes when last pin is removed; click again to close.

### v1.0.4
- Worker Service / Console App: the dashboard connects out of the box — `DashboardTokenStore` is registered automatically
- Standalone server applies the configured auth mode at startup
- CSV export: UTF-8 BOM for Excel / Windows compatibility

### v1.0.3
- Improved: filter script refined alongside the regex search feature
- Improved: footer and sidebar show the current package versions
- Improved: export split into separate `JSON` and `CSV` buttons
- Improved: CSV export — now dynamic: includes all enriched properties as extra columns (`RequestId`, `ElapsedMs`, `UserId`, `RequestPath` etc.) based on what is actually present in visible events

### v1.0.2
- Improved: filter script and SignalR start-up reliability
- Improved: export buttons labelled `JSON` / `CSV`

### v1.0.1
- **Copy correlation ID to clipboard** — ⧉ button inline next to correlation ID in detail panel; clicks copy the raw ID string with a 1.5 s ✓ confirmation; does not trigger row selection
- **Shareable URL with active filters** — active level, service, correlation, search, and time filters are encoded into the URL hash via `history.replaceState`; filters restore on page load before hub connection; share a pre-filtered view by copying the browser URL; hash clears on "Clear all"
- **Regex search toggle** — `.*` button next to search input; when active, the search string is compiled as a `RegExp` and matched against message, service, and correlation ID; invalid regex falls back to plain text silently and shows a red border on the input
- **Buffer capacity in stats bar** — `BUFFER 124 / 500` now reads the actual configured capacity from the server stats endpoint; reflects the `bufferSize` parameter passed to `WithDashboard(out sink, bufferSize: N)`
- **CSV export** — Export dropdown now offers JSON (existing) and CSV; format: `Timestamp,Level,Service,CorrelationId,Message` with proper quoting; pure client-side
- **Reconnect indicator** — topbar shows `Reconnecting (attempt N)…` during automatic SignalR reconnect, then flashes `Reconnected` for 2 seconds before returning to `Live`

### v1.0.0 (stable)
- First stable release — API surface unchanged from `1.0.6-preview`
- Bearer JWT mode: live logs stream without a page refresh — `accessTokenFactory` reads the JWT live on every reconnect
- SignalR connection start-up refined for all auth modes
- All 6 auth modes validated end-to-end

### v1.0.6-preview
- Bearer auth token input bar with JWT expiry detection
- Auth mode injected as `__AUTH_MODE__` — JS uses correct strategy per mode
- IP allowlist CIDR validation
- HTTP Basic auth support
- `ConfigureEndpoints()` extension point

### v1.0.5-preview
- Redis backplane support via `AddSinkSharpDashboardRedis()`
- Service filter sidebar
- Time filter (5m / 30m / 1h)
- Correlation ID click-to-filter

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
