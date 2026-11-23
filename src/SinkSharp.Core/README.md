# SinkSharp.Core

Fast structured logging pipeline for .NET 9 and .NET 10.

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

The queue is striped across CPU cores (one per core, up to 16; a single
stripe on a 2-core-or-smaller machine) so producer threads never contend on
a single channel — but as of 1.0.11, `QueueCapacity` itself is **not** split
per stripe. A single shared occupancy counter gates every write against the
full configured capacity, so whichever stripe(s) actually receive traffic
can use the whole budget. (Before 1.0.11, capacity was divided evenly per
stripe, and a burst that happened to concentrate on a few stripes — common
under the .NET ThreadPool's gradual thread growth — could drop events well
before the queue's total configured capacity was reached. That's fixed; see
the release notes below.) A floor of 1,000 applies to the total configured
capacity, not per stripe:

```csharp
.QueueCapacity(250_000)   // the full budget shared across all stripes
```

Every drop increments `TotalDropped` — nothing is ever lost silently or
double-counted — and is returned to the internal object pool rather than
left for the GC. Wire `TotalDropped` into your monitoring so a too-tight
capacity shows up as a metric in production, not a surprise:

```csharp
var dropped = queue.TotalDropped; // expose via your health check or metrics sink
```

---

## Performance

Benchmarks run on GitHub Actions CI (AMD EPYC 7763, 2 logical cores / 1 physical core, Ubuntu 26.04.1 LTS), .NET 9.0.23 runtime, BenchmarkDotNet v0.15.8.
Hot-path benchmarks: single producer thread, NullSink (in-memory). Serilog comparison: buffered file sink.
Ratios are more meaningful than absolute numbers — run on your own hardware to reproduce.

```
dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks
```

| Metric | SinkSharp | Serilog | Result |
|---|---|---|---|
| Hot path, 0 properties | **530.5 ns** | 3,038.1 ns | **5.7× faster** |
| Hot path, 1 property | **1,102.6 ns** | 2,212.0 ns | **2.0× faster** |
| Hot path, 3 properties | **1,457.6 ns** | 3,078.9 ns | **2.1× faster** |
| Allocation, 0 properties | **114 B** | 161 B | **29% less** |
| Allocation, 1 property | **192 B** | 360 B | **47% less** |
| Allocation, 3 properties | **365 B** | 472 B | **23% less** |
| Concurrent throughput, 4 threads | **3.893 ms** | 12.251 ms | **3.1× faster** |
| Producer scaling, 32 producers | **19.794 ms** | 35.701 ms | **1.8× faster** |
| Backpressure — caller with 10ms sink (vs plain sync Serilog) | **1.480 µs** | 10,095.253 µs | **Caller never waits** |
| E2E durability — events lost, all 9 producer/sink combinations | **0** | — | **Zero loss verified** |

---

## Release notes

### v1.0.11
- **Stripe-concentration drops fixed** — a single global occupancy counter now gates capacity across all stripes combined, instead of each stripe having its own even slice of the configured capacity. A burst that concentrates onto a few stripes (common under .NET ThreadPool thread growth) no longer drops events while most of the configured capacity sits unused elsewhere. Verified zero drops across Producers=1/8/32 on both a 2-core CI runner and a 20-core workstation.
- **Dropped events now returned to the object pool** instead of becoming GC garbage.
- **Exception-storm on shutdown fixed** — `ProcessAsync()` substitutes `CancellationToken.None` immediately once cancellation has already fired, instead of throwing/catching per event for the rest of a post-shutdown batch.
- **Thread-to-stripe collision skew fixed** — stripe assignment is now round-robin with thread-local caching instead of `ManagedThreadId % stripeCount`, which could map several distinct threads onto the same stripe by chance. Still exactly one stripe per thread for the queue's lifetime, preserving per-thread emission order.
- **Removed the parallel "rescue queue"** used for shutdown recovery — confirmed unnecessary and a measurable throughput cost (a second write + second set of atomics on every `Enqueue()`); removing it meaningfully improved concurrent throughput, especially on low-core machines.
- **Shutdown-drain correctness** — `DrainAndStopAsync()` now delivers every event exactly once, even when shutdown cancellation lands mid-flight, across both a single-sink pipeline and a multi-sink fan-out
- `LogPipeline.ProcessAsync()` awaits each sink individually and retries only the sink(s) genuinely cut short by cancellation — an already-completed sink is never invoked again for that event
- **Now multi-targets `net10.0` and `net9.0`** (previously `net9.0` only) — .NET 9 reached end of support on 2026-11-10; .NET 10 is the current LTS. This keeps the package installable on existing `net9.0` projects while adding a native `net10.0` build; a straight bump to `net10.0` alone would have broken installation for every `net9.0` consumer, since NuGet only lets a package be consumed by an equal-or-newer target framework. All SinkSharp packages, the samples, and the benchmark project move to the same `net10.0;net9.0` pair. One note: `dotnet run` on a sample or the benchmark project now needs `-f net10.0` (or `-f net9.0`) since there's no longer a single default target.
- **Changed:** on machines with 2 or fewer logical cores, the queue now uses a single stripe — no behavior change on 3+ core machines. `QueueCapacity` is now one shared budget across all stripes rather than split per stripe (see "Queue capacity & backpressure" above) — if you were padding it 2-5x to compensate for uneven per-stripe drops, that's no longer necessary.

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
