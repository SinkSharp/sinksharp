# SinkSharp.Core

Fast structured logging pipeline for .NET 9.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)

---

## Installation

```bash
dotnet add package SinkSharp.Core --version 1.0.11
```

---

## Quick start

```csharp
var builder = SinkSharpBuilder.Create()
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs/app.jsonl"), LogLevel.Warning);

var logger = builder.BuildLogger("MyApp");
logger.LogInformation("Order {OrderId} placed by {User}", 42, "alice");
```

### With ASP.NET Core (MEL integration)

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .MinimumLevelFor("Microsoft", LogLevel.Warning)
    .WithCorrelationId()
    .WithEnvironment("MyApp", builder.Environment.EnvironmentName)
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs/app.jsonl"), LogLevel.Warning));

app.UseSinkSharp(); // Web API / Minimal API: X-Correlation-Id middleware + ElapsedTime stopwatch
```

---

## Enrichers

Enrichers add properties to every log event on the background drainer thread.
HTTP context enrichers (`WithRequestId`, `WithUserContext`, `WithRequestPath`, `WithElapsedTime`)
are registered as caller-thread captures — they read from `HttpContext` on the request thread
where `IHttpContextAccessor` works.

| Enricher | Method | Project type | Properties stamped |
|---|---|---|---|
| Correlation ID | `.WithCorrelationId()` | All | `CorrelationId` |
| Environment | `.WithEnvironment(app, env)` | All | `AppName`, `Environment`, `MachineName` |
| Machine name | `.WithMachineName()` | All | `MachineName` |
| PII masking | `.WithPiiMasking()` | All | Masks existing string properties |
| Azure context | `.WithAzureContext()` | All | `AzureRegion`, `AzureResourceGroup`, `AzureSlot`, `AzureSubscriptionId`, `AzureSiteName`, `AzureInstanceId`, `K8sNamespace`, `K8sPodName` — **requires `SinkSharp.Enrichers.Azure`** |
| Request ID | `.WithRequestId()` / `AddSinkSharpRequestId()` | Web API only | `RequestId` |
| User context | `.WithUserContext()` | Web API only | `UserId`, `UserName`, `UserRole` (from `sub`, `name`, `role` JWT claims) |
| User context (custom claims) | `.WithUserContext(claims: ["userId", "personaId", "solutionName"])` | Web API only | Uses your actual JWT claim type names as property names |
| Request path | `.WithRequestPath()` / `AddSinkSharpRequestPath()` | Web API only | `HttpMethod`, `RequestPath` |
| Elapsed time | `.WithElapsedTime()` / `AddSinkSharpElapsedTime()` | Web API only | `ElapsedMs` — requires `app.UseSinkSharp()` |
| Filter | `.Filter(predicate)` | All | Drops events before enqueue — zero allocation for dropped events |
| Custom | `.WithEnricher(e)` | All | Whatever `IEnricher` adds |
| Custom conditional | `.WithEnricher(e, when: pred)` | All | Runs only when predicate returns true |

### Correlation ID — correct usage per project type

```csharp
// Web API / Minimal API — one line
app.UseSinkSharp();   // reads X-Correlation-Id header, generates if missing, sets AsyncLocal

// Worker Service / Console App — no HTTP pipeline, set manually per job
using var _ = CorrelationContext.Use(Guid.NewGuid().ToString("N")[..12]);
// Every log call inside this using block gets the CorrelationId stamped automatically
```

### User context with custom JWT claims

```csharp
// Builder fluent API (v1.0.10+) — no accessor argument needed
builder.Services.AddSinkSharp(options => options
    .WithUserContext()                                             // default: sub/name/role
    .WithUserContext(claims: ["userId", "personaId", "solutionName"])); // custom claim types

// Equivalent DI registration
builder.Services.AddHttpContextAccessor();
builder.Services.AddSinkSharpUserContext(claims: ["userId", "personaId", "solutionName"]);
```

---

## Sampling (v1.0.10)

Drop Debug / Info events probabilistically before enqueue to reduce noise at high request volumes.
Warning / Error / Critical are **never sampled** — always pass through.

```csharp
// Keep 10% of Debug, 50% of Info, all Warning and above
builder.Services.AddSinkSharp(options => options
    .WithSampling(new SamplingOptions
    {
        [LogLevel.Debug]       = 0.10,
        [LogLevel.Information] = 0.50,
    })
    ...);

// Simple single-level overload — keep 10% of Debug, all Info and above
.WithSampling(rate: 0.10, maxLevel: LogLevel.Debug)

// Custom ISampler implementation
.WithSampling(new MySampler())
```

Sampling runs inside `IsEnabled()` via `Random.Shared` (~2 ns overhead, thread-local, zero lock contention).
Dropped events cost nothing — no allocation, no enqueue.

---

## Queue capacity & backpressure

`QueueCapacity` (default 50,000) bounds the Info/Debug/Warn channel only.
**Error and Critical events bypass it entirely** — they use a separate unbounded
channel and are never dropped, regardless of this setting.

That capacity is split across internal stripes (one per CPU core, up to 16) so
producer threads never contend on a single channel. Each stripe has a floor of
1,000 events, so a small configured `QueueCapacity` on a high-core-count machine
can end up with more total capacity than you asked for (e.g. `QueueCapacity(500)`
on 16 cores still allocates 16,000 — 1,000 × 16 stripes). Under a sustained burst
from many concurrent threads, load across those stripes won't be perfectly even
either — so a `QueueCapacity` sized exactly at your expected peak burst can drop
more Info/Debug/Warn events during that burst than the raw number suggests. Size
it with real headroom instead — 2-5x your expected peak, not the exact figure:

```csharp
.QueueCapacity(250_000)   // sized well above expected peak burst, not at it
```

Every drop increments `TotalDropped` — nothing is ever lost silently or
double-counted. Wire it into your monitoring so a too-tight capacity shows up as
a metric in production, not a surprise:

```csharp
var dropped = queue.TotalDropped; // expose via your health check or metrics sink
```

---

## Performance

Benchmarks run on .NET 9.0.20, Windows 11, X64 RyuJIT AVX2, BenchmarkDotNet v0.14.0.
Hot-path benchmarks: single producer thread, NullSink (in-memory). Serilog comparison: buffered file sink.
Ratios are more meaningful than absolute numbers — run on your own hardware to reproduce.

```
dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks
```

| Metric | SinkSharp | Serilog | Result |
|---|---|---|---|
| Hot path no enrichers | **843 ns** | 2,672 ns | **3.2× faster** |
| Hot path all enrichers | **795 ns** | 2,672 ns | **3.4× faster** |
| IsEnabled fast-exit (below min level) | **6 ns / 0 B** | — | |
| Mean — mixed load | **1.33 µs** | 2.82 µs | **2.1× faster** |
| P95 tail — mixed load | **1.82 µs** | 3.70 µs | **2.0× lower tail** |
| Allocation 0 props | **80 B** | 161 B | **50% less** |
| Allocation 3 props | **341 B** | 473 B | **28% less** |
| Lock contentions @ 4 threads | **~0** | 1,575 | **Near-zero** |
| Backpressure — caller with 10ms sink | **715 ns** | blocked | **Caller never waits** |
| E2E durability — events lost | **0** | — | **Zero loss verified** |

---

## Release notes

### v1.0.11
- **Shutdown-drain correctness** — `DrainAndStopAsync()` now delivers every event exactly once, even when shutdown cancellation lands mid-flight, across both a single-sink pipeline and a multi-sink fan-out
- `LogPipeline.ProcessAsync()` awaits each sink individually and retries only the sink(s) genuinely cut short by cancellation — an already-completed sink is never invoked again for that event

### v1.0.10 — Core / v1.0.5 — Dashboard
- **Pluggable sampling** — `ISampler` + `PercentageSampler`; `.WithSampling()` three overloads (dict, rate+maxLevel, custom)
- **`WithUserContext()` fluent overloads** — no accessor argument needed; custom JWT claim types; fixes hardcoded `sub`/`name`/`role` ignoring `AddSinkSharpUserContext(claims:[...])`
- **Dashboard: property filter panel** — `Props` button; filter by structured key/value (Dashboard 1.0.5)
- **Dashboard: log bookmarking + pinned view** — 🔖 pin rows; `📌 Only` and `⊞ Pinned` toolbar buttons (Dashboard 1.0.5)
- 240 tests passing

### v1.0.8
- Reliability hardening across the queue, drainers and event pool — multi-sink fan-out, shutdown sequencing, `TotalDropped` accounting and category-prefix matching
- Added: `SinkSharpLogger.ClearCallerCaptures()`, `SinkFailureCount` observable counter
- 230 tests passing

### v1.0.7
- `DrainAndStopAsync()` awaits all drainer tasks for a complete flush at shutdown
- Hot path runs free of lock contention

### v1.0.6
- Added: `AddSinkSharpRequestId()` — stamps `RequestId` from `HttpContext.TraceIdentifier`
- Added: `AddSinkSharpUserContext()` — stamps `UserId`, `UserName`, `UserRole` (authenticated requests only)
- Added: `AddSinkSharpRequestPath()` — stamps `HttpMethod` + `RequestPath`
- Added: `AddSinkSharpElapsedTime()` — stamps `ElapsedMs` since request start (requires `app.UseSinkSharp()`)
- All four require `builder.Services.AddHttpContextAccessor()`

### v1.0.5
- Added: `WriteTo(sink, minLevel)` — per-sink minimum level; `WithDashboard(out sink, minLevel)`
- Added: `WithMachineName()`, `.Filter(predicate)`, `.WithEnricher(when: predicate)`
- Added: `SetGlobalLevel()` / `GetGlobalLevel()` — change minimum level at runtime without restart
- Added: `app.UseSinkSharp()` — X-Correlation-Id middleware + ElapsedTime stopwatch

### v1.0.4
- `DisposeAsync()` is idempotent — safe to call more than once
- PII masking covers phone numbers in the `(555) 123-4567` format

### v1.0.1
- PII masking covers additional email address formats

### v1.0.0
- Initial release: striped async channel queue (1 channel per CPU core, max 16), MEL `ILogger<T>` + `ILoggerFactory` compatible, object pool, MessageTemplate cache, PII masking, CorrelationId enricher


## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
