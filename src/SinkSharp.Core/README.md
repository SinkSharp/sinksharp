# SinkSharp.Core

Fast structured logging pipeline for .NET 9 and .NET 10.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)

---

## Installation

```bash
dotnet add package SinkSharp.Core --version 1.2.1
```

---

## Quick start

```csharp
var builder = SinkSharpBuilder.Create()
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs", "MyApp"),  LogLevel.Warning);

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
    .WriteTo(new RollingFileSink("logs", "MyApp"),  LogLevel.Warning));

app.UseSinkSharp(); // Web API / Minimal API: X-Correlation-Id middleware + ElapsedTime stopwatch
```

---

## Configuration (appsettings.json)

Most config-driven setups just need to change log verbosity per environment without a
rebuild — turn down `Microsoft`/`System` noise, bump one noisy category to `Debug` while
chasing a bug, raise the bar in production. `ReadFrom(IConfiguration)` covers exactly
that, in a `MinimumLevel` section:

```json
{
  "SinkSharp": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft": "Warning",
        "MyApp.Orders": "Debug"
      }
    }
  }
}
```

```csharp
builder.Services.AddSinkSharp(options => options
    .ReadFrom(builder.Configuration)   // apply MinimumLevel:Default / :Override first
    .WithCorrelationId()
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink()));
```

A later explicit `.MinimumLevel(...)` or `.MinimumLevelFor(...)` call still wins over
whatever `ReadFrom` read, since both just set the same value — so you can use the config
file for the common case and override in code for anything unusual.

Level names match `LogLevel`'s own members (`Trace`, `Debug`, `Information`, `Warning`,
`Error`, `Critical`, `None`) — note that `Verbose` and `Fatal` aren't among them; use
`Trace` and `Critical` instead. An unrecognized level name throws at startup with the list of valid names, rather than
silently falling back to a default — a typo in a config file is much easier to miss than
a clear failure the moment the app starts.

Sinks, enrichers, and sampling stay explicit in code via the fluent builder above — the
config file only drives verbosity, which keeps what's actually wired up to your app
fully visible and discoverable in one place rather than split across code and JSON.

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
| Static property | `.WithProperty(key, value)` | All | A fixed key/value stamped on every event — captured once at registration |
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

### Fixed properties on every event

`.WithProperty(key, value)` is a one-line way to stamp a constant key/value pair on every
log event — an app name, a region, a deployment slot — without writing a custom `IEnricher`.
The value is captured once, at registration time, and never re-evaluated:

```csharp
builder.Services.AddSinkSharp(options => options
    .WithProperty("Application", "Campaign.Api")
    .WithProperty("Region", "APAC"));
```

### Ambient properties with `PushProperty` / `BeginScope`

For values that vary per call site rather than being fixed for the whole app, use
`PushProperty` (or the standard `ILogger.BeginScope(...)` pattern) to attach one or more
properties to every log call made while the scope is active — handy for tagging a batch
job run, a background work item, or a block of related calls with a shared identifier:

```csharp
using (logger.PushProperty("TenantId", tenantId))
{
    logger.LogInformation("Processing order {OrderId}", orderId);
    logger.LogInformation("Order {OrderId} shipped", orderId);
    // Both lines above carry TenantId automatically.
}

// The standard Microsoft.Extensions.Logging pattern also works:
using (logger.BeginScope(new Dictionary<string, object?> { ["BatchId"] = batchId }))
{
    logger.LogInformation("Row {RowNumber} processed", rowNumber);
}
```

> **In a DI (ASP.NET Core) app:** `BeginScope` works on any injected `ILogger<T>` — it's
> part of the standard `ILogger` interface. `PushProperty` does not: it's declared on
> `ISinkSharpLogger`, and the generic `ILogger<T>` that dependency injection hands you is
> `Microsoft.Extensions.Logging`'s own wrapper type, which doesn't expose it. To call
> `PushProperty` in a DI app, resolve the logger via `ILoggerFactory` instead and cast:
>
> ```csharp
> var log = (ISinkSharpLogger)loggerFactory.CreateLogger("Batch");
> using (log.PushProperty("BatchId", batchId))
> {
>     log.LogInformation("Row {RowNumber} processed", rowNumber);
> }
> ```
>
> Outside DI — e.g. `builder.BuildLogger("MyApp")` from the Quick start above — the
> returned logger already implements `ISinkSharpLogger`, so `PushProperty` just works.

Scopes nest (an inner `PushProperty`/`BeginScope` adds to, rather than replaces, an outer
one) and are read on the caller thread per log call, so they compose safely across nested
`using` blocks and async call chains within the same logical call context.

---

## Request logging

`app.UseSinkSharpRequestLogging(...)` logs one structured summary line per HTTP request
(method, path, status code, elapsed time), so you get consistent request-level visibility
without every endpoint needing its own logging code.

```csharp
app.UseSinkSharpRequestLogging(opts =>
{
    // Customize the message template (default shown):
    opts.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {ElapsedMs}ms";

    // Pick the level per request (default: Error on exception or 5xx, else Information):
    opts.GetLevel = (httpContext, elapsedMs, exception) =>
        exception is not null || httpContext.Response.StatusCode >= 500
            ? LogLevel.Error
            : LogLevel.Information;

    // Attach extra one-off properties to just the summary line:
    opts.EnrichDiagnosticContext = (diag, httpContext) =>
    {
        diag.Set("TraceId", httpContext.TraceIdentifier);
        diag.Set("UserAgent", httpContext.Request.Headers.UserAgent.ToString());
    };

    // Include the query string in the logged RequestPath (default: false):
    opts.IncludeQueryInRequestPath = true;
});
```

> **Placement matters for the logged `StatusCode` on an unhandled exception.** This
> middleware reads `context.Response.StatusCode` in a `finally` block right as it
> rethrows, so it only sees a response status set by something *inside* it (closer to
> your endpoints) — not by an exception-handling middleware registered *outside* it
> (closer to the start of the pipeline). The `Level` is unaffected either way, since
> `GetLevel`'s `exception is not null` check fires regardless of status code — but if
> you want the final `StatusCode` in the summary line to read `500` rather than
> whatever it was before the exception (typically `200`), register
> `app.UseSinkSharpRequestLogging()` **after** `app.UseExceptionHandler(...)`
> (production) so the handler's `500` is already set by the time this middleware's
> `_next(context)` call returns normally. In Development, ASP.NET Core auto-registers
> the Developer Exception Page *before* any of your own `app.Use...` calls, so it will
> always sit outside this middleware — the summary line's `StatusCode` for an
> unhandled exception will show the pre-exception value there regardless of where you
> place this call. This is standard ASP.NET Core middleware-ordering behavior, not
> specific to SinkSharp — the same caveat applies to any request-logging middleware
> that reads the response status in a `finally` block.

The summary line is logged in a `finally` block, so it's emitted even when the request
pipeline throws — the exception is attached to the log event and also rethrown, so your
existing exception handling (a global error handler, for example) still runs unaffected.

Properties set via `EnrichDiagnosticContext` are attached only to that one request's
summary event, using the same `BeginScope` mechanism as [ambient properties](#ambient-properties-with-pushproperty--beginscope) above — no dedicated `IEnricher` required.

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
a single channel. As of 1.0.11, `QueueCapacity` is a single shared budget
gated by one occupancy counter across all stripes — not split per stripe —
so whichever stripe(s) actually receive traffic can use the whole budget,
even under an uneven burst concentrated on just a few of them. (Earlier
versions split capacity evenly per stripe instead; see the release notes
below for what changed.) A floor of 1,000 applies to the total configured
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

### v1.2.2
- **Fixed: `WithPiiMasking()` could corrupt GUIDs and trace/span IDs.** The phone/SSN/credit-card patterns only guarded against adjacent *digits*, not adjacent hex letters, and their digit-group separators are optional — so a GUID or a raw hex trace/span ID containing a run of roughly 10+ consecutive decimal digits could be partially overwritten (e.g. a GUID ending in `...9c22-1234567890b9` came out as `...9c22-***-***-****b9`). GUIDs and hex identifiers (any run of 8+ hex characters containing at least one `A-F` letter) are now protected from those patterns before they run, then restored afterward — real phone numbers, SSNs, and credit cards are still masked exactly as before.
- New tests: `Mask_Guid_NotMasked`, `Mask_HexTraceOrSpanId_NotMasked`, `Mask_GuidAndRealPii_OnlyPiiMasked`, `Enrich_TraceIdProperty_NotMasked`.
- No breaking API changes — `Mask()`'s signature and behavior for genuine PII are unchanged.

### v1.2.1
- **Improved: shutdown retry targeting.** `DrainAndStopAsync()` now retries only the sink(s) whose work was safely interrupted, so a slow sink no longer risks delivering the same event twice when a shutdown cancellation lands in the middle of its call.
- **Added: `ISink.SupportsSafeShutdownRetry`** (default `true`) — lets each sink declare whether retrying it after an in-flight shutdown cancellation is safe, instead of the pipeline using one answer for every sink. `SinkSharp.Sinks.Kafka.KafkaLogSink` opts out (`false`), since its produce calls may already have committed before cancellation is observed — a sink that opts out and is cancelled mid-flight is recorded as an unconfirmed sink failure instead of retried.
- **Fixed: `ISinkSharpLogger.BeginScope(...)`** now correctly removes its pushed properties when the scope's `using` block disposes, matching `PushProperty`'s existing behavior exactly — scoped properties now apply only for the lifetime of their scope.
- **Added: distributed-trace correlation reaches every sink.** `SinkSharpLogger.BuildEvent` captures `Activity.Current`'s `TraceId`/`SpanId` on the caller thread — the same place and reason `CorrelationId` already was — exposed as the new `LogEvent.TraceId`/`LogEvent.SpanId` properties (backed by `Properties["trace.id"]`/`["span.id"]`). Runs on every `Log()` call automatically, no configuration needed.
- `SinkSharp.Sinks.Kafka.KafkaLogSink` (both its JSON body's `trace.id`/`span.id` and its `PartitionKey` fallback) and `SinkSharp.Sinks.OpenTelemetry`'s `OtlpLogRecordBuilder` now read `LogEvent.TraceId`/`SpanId` directly, so trace correlation reaches Kafka messages and OTLP log records consistently. Requires `SinkSharp.Sinks.Kafka` 1.0.0+ / `SinkSharp.Sinks.OpenTelemetry` 1.0.4+ to take effect in those packages.
- New tests: `BeginScope_PropertyIsVisibleWhileScopeIsOpen_AndGoneAfterDispose`, `BeginScope_NestedScopes_PopInLifoOrderAndLeaveNothingBehind`, `Logger_CapturesActivityTraceId_OnCallerThread_EvenAfterActivityEnds`.
- No breaking API changes — `LogEvent.TraceId`/`SpanId` are new, additive properties.

### v1.2.0
- **Added: `.WithProperty(key, value)`** — stamps a fixed key/value pair on every log event. The value is captured once at registration and never re-evaluated — zero per-event cost beyond the one dictionary write every enricher already performs.
- **Added: `app.UseSinkSharpRequestLogging(opts => ...)`** — logs one structured summary line per HTTP request (method, path, status code, elapsed time). Logged in a `finally` block, so it's emitted even when the pipeline throws; the exception is attached and also rethrown. `opts.MessageTemplate`, `opts.GetLevel`, `opts.IncludeQueryInRequestPath`, and `opts.EnrichDiagnosticContext` are all configurable — see "Request logging" above.
- **Documented and tested (no code change — this already shipped):** `ISinkSharpLogger.PushProperty(key, value)` and the standard `ILogger.BeginScope(...)` pattern for ambient properties. Both were implemented but undocumented prior to this release — see "Ambient properties with PushProperty / BeginScope" above.
- 608 tests passing (304 per TFM, net9.0 and net10.0), including 16 new tests for this release.
- No breaking changes — safe to upgrade from 1.1.0.

### v1.1.0
- **Added: appsettings.json MinimumLevel configuration** — `builder.ReadFrom(configuration)` binds `MinimumLevel:Default` and `MinimumLevel:Override:<category>` from an `IConfiguration` section (see "Configuration (appsettings.json)" above). Mixes freely with code-based `MinimumLevel()`/`MinimumLevelFor()` — whichever call runs later in the fluent chain wins for a given category.
- An unrecognized level name throws `InvalidOperationException` at startup with the offending section path and value — a config typo fails fast rather than being silently ignored.
- Deliberately scoped to minimum levels only; sinks, enrichers and sampling remain code-only. No effect on the standard ASP.NET Core `Logging:LogLevel` section, and no hot-path/performance impact — it runs once at startup, before `BuildLogger()`.
- 576 tests passing (288 per TFM, net9.0 and net10.0), including 11 new tests for this feature.

### v1.0.11
- **Capacity is now one shared budget across all stripes** — a single global occupancy counter gates every stripe combined, instead of splitting an even slice to each. Whichever stripe(s) actually receive traffic can use the whole configured budget, even under a burst that concentrates onto just a few of them (common under .NET ThreadPool thread growth). Verified zero drops across Producers=1/8/32 on both a 2-core CI runner and a 20-core workstation.
- **Dropped events return to the object pool for reuse**, same as processed events.
- **Shutdown drains cleanly** — `ProcessAsync()` substitutes `CancellationToken.None` immediately once cancellation has already fired, so the rest of a post-shutdown batch completes without throwing/catching per event.
- **Stripe assignment is now round-robin with thread-local caching**, spreading threads evenly across stripes (previously `ManagedThreadId % stripeCount`). Still exactly one stripe per thread for the queue's lifetime, preserving per-thread emission order.
- **Concurrent throughput improved, especially on low-core machines** — removed the parallel "rescue queue" used for shutdown recovery. Confirmed unnecessary (a channel's own reader already recovers buffered items reliably after cancellation), so removing it eliminates a second write and a second set of atomics on every `Enqueue()`.
- **Shutdown-drain correctness** — `DrainAndStopAsync()` now delivers every event exactly once, even when shutdown cancellation lands mid-flight, across both a single-sink pipeline and a multi-sink fan-out
- `LogPipeline.ProcessAsync()` awaits each sink individually and retries only the sink(s) genuinely cut short by cancellation — an already-completed sink is never invoked again for that event
- **Now multi-targets `net10.0` and `net9.0`** (previously `net9.0` only) — .NET 9 reached end of support on 2026-11-10; .NET 10 is the current LTS. This keeps the package installable on existing `net9.0` projects while adding a native `net10.0` build; a straight bump to `net10.0` alone would have broken installation for every `net9.0` consumer, since NuGet only lets a package be consumed by an equal-or-newer target framework. All SinkSharp packages, the samples, and the benchmark project move to the same `net10.0;net9.0` pair. One note: `dotnet run` on a sample or the benchmark project now needs `-f net10.0` (or `-f net9.0`) since there's no longer a single default target.
- **Changed:** on machines with 2 or fewer logical cores, the queue now uses a single stripe — no behavior change on 3+ core machines. `QueueCapacity` is now one shared budget across all stripes rather than split per stripe (see "Queue capacity & backpressure" above) — if you were padding it 2-5x for extra headroom, that's no longer necessary.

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
