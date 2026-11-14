# SinkSharp.Sinks.Dashboard

Real-time log dashboard for ASP.NET Core — free, included with SinkSharp, no separate licence required.
Mounts on your existing app at the same host and port. No extra process, no extra port.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard)

---

## Installation

```bash
dotnet add package SinkSharp.Core --version 1.0.9
dotnet add package SinkSharp.Sinks.Dashboard --version 1.0.5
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
| **📌 Only toolbar button** — show only pinned in main log list | **v1.0.5** |
| **⊞ Pinned toolbar button** — full-screen pinned view, auto-closes on last unpin | **v1.0.5** |

---

## Dependencies

| Package | Version |
|---|---|
| SinkSharp.Core | ≥ 1.0.9 |
| Microsoft.AspNetCore.SignalR | via framework |

---

## Release notes

### v1.0.5
- **Property filter panel** — `Props` toolbar button opens a panel to filter by any structured property key/value. Dynamic key dropdown built from events in the current buffer. Multiple filters AND-ed with existing level/text/time filters. Filter badges with individual remove.
- **Log event bookmarking / pinning** — 🔖 button per row. Sticky `Pinned` section above log list. Max 10 pins; oldest auto-dropped when limit reached. Cleared on `Clear All` and page refresh.
- **`📌 Only` toolbar button** — filters main log list to pinned events only; non-pinned rows faded to 18% opacity. Auto-disables when last pin is removed.
- **`⊞ Pinned` toolbar button** — full-screen dedicated Pinned view replacing the log list. Sticky header with count, `Unpin all`, `← Back to logs`. Auto-closes when last pin is removed; click again to close.

### v1.0.4
- Fixed: Dashboard now connects in Worker Service / Console App — `DashboardTokenStore` DI registration was missing; dashboard failed to connect silently
- Fixed: Auth mode now loads correctly in standalone server — `__AUTH_MODE__` placeholder not replaced at startup
- Fixed: CSV export renders special characters correctly — UTF-8 BOM added for Excel / Windows compatibility

### v1.0.3
- Fixed: JS SyntaxError (`Unexpected end of input`) — `matchesFilter()` had mismatched braces introduced by the regex search feature; dashboard page failed to load entirely
- Fixed: Footer version — was hardcoded `SinkSharp v1.0.4 · Dashboard v1.0.0`; now reads correct versions
- Fixed: Sidebar version — was showing `v1.0.5-preview`; now correct
- Fixed: Export button — was still a single `Export` button; now correctly split into `JSON` and `CSV`
- Improved: CSV export — now dynamic: includes all enriched properties as extra columns (`RequestId`, `ElapsedMs`, `UserId`, `RequestPath` etc.) based on what is actually present in visible events

### v1.0.2
- Fixed: JS SyntaxError at dashboard:1161 — unclosed brace in `matchesFilter()` broke the SignalR connection; dashboard page showed blank with console error
- Fixed: Export button label showing `Export` instead of `JSON` / `CSV`

### v1.0.1
- **Copy correlation ID to clipboard** — ⧉ button inline next to correlation ID in detail panel; clicks copy the raw ID string with a 1.5 s ✓ confirmation; does not trigger row selection
- **Shareable URL with active filters** — active level, service, correlation, search, and time filters are encoded into the URL hash via `history.replaceState`; filters restore on page load before hub connection; share a pre-filtered view by copying the browser URL; hash clears on "Clear all"
- **Regex search toggle** — `.*` button next to search input; when active, the search string is compiled as a `RegExp` and matched against message, service, and correlation ID; invalid regex falls back to plain text silently and shows a red border on the input
- **Buffer capacity in stats bar** — `BUFFER 124 / 500` now reads the actual configured capacity from the server stats endpoint; reflects the `bufferSize` parameter passed to `WithDashboard(out sink, bufferSize: N)`
- **CSV export** — Export dropdown now offers JSON (existing) and CSV; format: `Timestamp,Level,Service,CorrelationId,Message` with proper quoting; pure client-side
- **Reconnect indicator** — topbar shows `Reconnecting (attempt N)…` during automatic SignalR reconnect, then flashes `Reconnected` for 2 seconds before returning to `Live`

### v1.0.0 (stable)
- First stable release — API surface unchanged from `1.0.6-preview`
- Fixed: live logs now stream correctly in bearer JWT auth mode without requiring a page refresh — `accessTokenFactory` reads the JWT live on every reconnect
- Fixed: JS syntax error (`Unexpected token ';'`) that prevented SignalR connecting in all auth modes — caused by misplaced `return` statement in `selectRow()`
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

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
