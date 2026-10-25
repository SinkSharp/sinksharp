# SinkSharp.Sinks.Dashboard

Real-time log dashboard for ASP.NET Core — free, included with SinkSharp, no separate licence required.
Mounts on your existing app at the same host and port. No extra process, no extra port.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)

---

## Installation

```bash
dotnet add package SinkSharp.Core --version 1.0.8
dotnet add package SinkSharp.Sinks.Dashboard --version 1.0.4
```

---

## Setup

### Web API / Minimal API (same host, same port)

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink, minLevel: LogLevel.Information)  // UI: no debug noise
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs/app.jsonl"), LogLevel.Warning));

builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");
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
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(
        builder.Configuration["Redis:ConnectionString"],
        options => options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));

app.UseSinkSharpDashboard("/sinksharp/dashboard");
```

Merges log streams from all replicas into one dashboard view — no sticky sessions needed.
Safe to reuse your existing Redis — SinkSharp uses its own channel prefix.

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
Token expiry is decoded from the `exp` claim and a refresh bar appears 60s before expiry.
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

## Features

- Real-time event stream via SignalR WebSocket
- Buffer replay — last 500 events on connect
- Level filter (All / Error / Critical / Warning / Info / Debug)
- Full-text search by message, service, or correlation ID
- Click correlation ID to trace a complete request
- Properties tab with structured key/value display
- Stack trace tab for exceptions
- Time filter — All / last 5m / 30m / 1h
- Export visible events as JSON
- Dark / light theme toggle
- PII-masked values displayed correctly
- Works with `UsePathBase()`, reverse proxy, Kubernetes ingress
- Copy correlation ID to clipboard — ⧉ button in detail panel, 1.5s confirmation
- Shareable URL with active filters — filters encoded in URL hash, restored on page load
- Regex search toggle — `.*` button switches between plain text and RegExp search
- Buffer capacity in stats bar — shows actual configured capacity, not hardcoded 500
- CSV export alongside JSON — Export button offers JSON and CSV formats
- Reconnect indicator — topbar shows `Reconnecting (attempt N)…` and flashes `Reconnected`
- JWT expiry warning — 60s before expiry, token bar reappears

---

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | 1.0.5 |
| Microsoft.AspNetCore.SignalR | via framework |

---

## Release notes

### v1.0.4
- Dashboard connects correctly in Worker Service and Console App — DashboardServer DI registration fixed
- Auth mode correctly applied in standalone server — __AUTH_MODE__ placeholder replacement added
- CSV export renders non-ASCII characters correctly — UTF-8 BOM added

### v1.0.3
- Fixed JS SyntaxError (`Unexpected end of input`) — `matchesFilter()` had mismatched braces
  introduced by the regex search feature; dashboard page failed to load entirely
- Fixed footer version — was hardcoded `SinkSharp v1.0.4 · Dashboard v1.0.0`; now `v1.0.5 · v1.0.3`
- Fixed sidebar version — was showing `v1.0.5-preview`; now `v1.0.5`
- Fixed Export button — was still a single `Export` button; now correctly split into `JSON` and `CSV`
- Improved CSV export — now dynamic: includes all enriched properties as extra columns
  (`RequestId`, `ElapsedMs`, `UserId`, `UserName`, `RequestPath` etc.) based on what is
  actually present in the visible events. Previously limited to the fixed 5 base columns.

### v1.0.2
- Fixed JS SyntaxError at dashboard:1161 — unclosed brace in `matchesFilter()` broke the
  SignalR connection; dashboard page showed blank with console error
- Fixed Export button label showing `Export` instead of `JSON` / `CSV`

### v1.0.1
- Copy correlation ID to clipboard — ⧉ button inline next to correlation ID in detail panel.
  Clicks copy the raw ID string with a 1.5s ✓ confirmation. Does not trigger row selection.
- Shareable URL with active filters — active level, service, correlation, search, and time filters
  are encoded into the URL hash via `history.replaceState`. Filters restore on page load before
  hub connection. Share a pre-filtered view by copying the browser URL. Hash clears on "Clear all".
- Regex search toggle — `.*` button next to search input. When active, the search string is compiled
  as a `RegExp` and matched against message, service, and correlation ID. Invalid regex falls back
  to plain text silently and shows a red border on the input.
- Buffer capacity in stats bar — `BUFFER 124 / 500` now reads the actual configured capacity from
  the server stats endpoint (`bufferCapacity` field in the stats JSON). Reflects the `bufferSize`
  parameter passed to `WithDashboard(out sink, bufferSize: N)`.
- CSV export alongside JSON — Export dropdown now offers JSON (existing) and CSV.
  Format: `Timestamp,Level,Service,CorrelationId,Message` with proper quoting. Pure client-side.
- Reconnect indicator with retry count — topbar shows `Reconnecting (attempt N)…` during automatic
  SignalR reconnect, then flashes `Reconnected` for 2 seconds before returning to `Live`.
- Core dependency updated to 1.0.5

### v1.0.0 (stable)
- First stable release — API surface unchanged from `1.0.6-preview`
- Fixed: live logs now stream correctly in bearer JWT auth mode without requiring
  a page refresh — `accessTokenFactory` reads the JWT live on every reconnect
- Fixed: JS syntax error (`Unexpected token ';'`) that prevented SignalR connecting
  in all auth modes — caused by misplaced `return` statement in `selectRow()`
- All 6 auth modes validated in production

### v1.0.6-preview
- Bearer auth token input bar with JWT expiry detection
- Auth mode injected as `__AUTH_MODE__` — JS uses correct strategy per mode
- IP allowlist CIDR validation
- HTTP Basic auth support
- `ConfigureEndpoints()` escape hatch

### v1.0.5-preview
- Redis backplane support via `AddSinkSharpDashboardRedis()`
- Service filter sidebar
- Time filter (5m / 30m / 1h)
- Correlation ID click-to-filter
