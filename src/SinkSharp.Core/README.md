# SinkSharp.Core

Fast structured logging pipeline for .NET 9.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)

---
## Dashboard UI

<img width="1917" height="905" alt="SinkSharp_Dashboard" src="https://github.com/user-attachments/assets/3e9438c1-b5c9-4ca8-b025-6872b3ccad12" />


## Installation

```bash
dotnet add package SinkSharp.Core --version 1.0.6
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
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new RollingFileSink("logs/app.jsonl")));
```

---

## Enrichers

```csharp
builder.Services.AddSinkSharp(options => options
    // All project types
    .WithCorrelationId()                  // CorrelationId from AsyncLocal
    .WithEnvironment("MyApp", "Prod")     // AppName, Environment, MachineName
    .WithMachineName()                    // MachineName only (no app/env needed)
    .WithPiiMasking()                     // email/card/SSN/phone masking
    .WithAzureContext()                   // Azure App Service / AKS context

    .WithRequestId(accessor)              // RequestId from HttpContext.TraceIdentifier
    .WithUserContext(accessor)            // UserId, UserName, UserRole (authenticated only)
    .WithRequestPath(accessor)            // HttpMethod + RequestPath
    .WithElapsedTime(accessor)            // ElapsedMs since request start

    // Structured filter — zero allocation for dropped events
    .Filter(e => !e.MessageTemplate.Contains("health"))

    // Conditional enrichment — enricher runs only when predicate is true
    // Conditional enrichment — implement IEnricher and register with a predicate:
    // .WithEnricher(new TimestampEnricher(), when: e => e.Level >= LogLevel.Warning)
    // TimestampEnricher example: bag.AddOrUpdate("UtcTimestamp", DateTime.UtcNow.ToString("O"))

    // Per-sink minimum level
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)    // everything
    .WriteTo(new RollingFileSink("logs", "MyApp"), LogLevel.Warning));  // disk: warnings+;

// Web API / Minimal API — one line: X-Correlation-Id header + ElapsedTime stopwatch
app.UseSinkSharp();

// HTTP context enrichers (Web API / Minimal API only)
// AddHttpContextAccessor() must come before any enricher below
builder.Services.AddHttpContextAccessor();
builder.Services.AddSinkSharpRequestId();    // stamps RequestId on every request
builder.Services.AddSinkSharpRequestPath();  // stamps HttpMethod + RequestPath
builder.Services.AddSinkSharpElapsedTime();  // stamps ElapsedMs since request start
builder.Services.AddSinkSharpUserContext();  // stamps UserId, UserName, UserRole (auth only)

// Console App / Worker Service — no HTTP pipeline
// Use CorrelationContext.Use() per operation and Stopwatch for elapsed time
using (CorrelationContext.Use("job-001"))
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    // ... do work ...
    sw.Stop();
    logger.Log(LogLevel.Information,
        "Job {JobId} complete — {Count} items in {ElapsedMs}ms", jobId, count, sw.ElapsedMilliseconds);
    // ElapsedMs appears in console properties line, dashboard Properties tab, and CSV export
}

// Runtime level — no restart needed
SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.Debug);  // enable debug temporarily
SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None);   // restore startup level
```

---

## Performance

Benchmarks run on .NET 9.0.20, Windows 11, 8-core machine.

| Metric | SinkSharp | Serilog | Result |
|---|---|---|---|
| Hot path no enrichers | **497 ns** | 1,898 ns | 3.8× faster |
| Hot path all enrichers | **568 ns** | 1,898 ns | 3.3× faster |
| P99 mixed load (80/15/5) | **448 ns** | 2,246 ns | 5.0× faster |
| Allocation 0 props | **80 B** | 161 B | 50% less |
| Allocation 3 props | **360 B** | 473 B | 24% less |
| Lock contentions (hot path) | **~0** | 866 | Near-zero vs 866 |
| Sustained 8 threads | **4,600 μs** | 6,534 μs | 1.4× faster |

---

## Architecture

- Striped async channel queue — one channel per CPU core (max 16)
- Bounded `DropOldest` for Info/Debug/Warn; unbounded for Error/Critical — critical events are never dropped
- Background drainer thread — caller enqueues and returns in ~150ns
- LogEvent object pool — reduced allocation and GC pressure under sustained load
- `MessageTemplate` parsed and cached on first use

---

## Release notes

### v1.0.6
- `AddSinkSharpRequestId()` — stamps `RequestId` on every HTTP request event
- `AddSinkSharpUserContext()` — stamps `UserId`, `UserName`, `UserRole` (authenticated only)
- `AddSinkSharpRequestPath()` — stamps `HttpMethod` + `RequestPath`
- `AddSinkSharpElapsedTime()` — stamps `ElapsedMs` since request start (requires `app.UseSinkSharp()`)

### v1.0.5
- `WithMachineName()` — standalone machine/pod name enricher
- `WithRequestId(accessor)` — stamps `RequestId` from `HttpContext.TraceIdentifier`
- `WithUserContext(accessor)` — stamps `UserId`, `UserName`, `UserRole`; safe for anonymous endpoints
- `WithRequestPath(accessor)` — stamps `HttpMethod` and `RequestPath`
- `WithElapsedTime(accessor)` — stamps `ElapsedMs` since request start; needs `app.UseSinkSharp()`
- `WriteTo(sink, minLevel)` — per-sink minimum log level independent of global minimum
- `.Filter(predicate)` — drop events before enqueue; zero allocation for dropped events
- `.WithEnricher(enricher, when: predicate)` — conditional enrichment by level or category
- `SinkSharpLoggerFactory.SetGlobalLevel(level)` — runtime level change without restart
- `app.UseSinkSharp()` — one-line middleware: X-Correlation-Id + ElapsedTime stopwatch
- `AddSinkSharpRequestId()`, `AddSinkSharpUserContext()`, `AddSinkSharpRequestPath()`, `AddSinkSharpElapsedTime()` DI helpers

### v1.0.4
- Fixed: `DisposeAsync()` is now idempotent — calling it multiple times no longer
  throws `ObjectDisposedException`. Uses `Volatile.Read` / `Interlocked.Exchange` guard.

### v1.0.3
- Performance: `EnsureCapacity()` called before property extraction

### v1.0.2
- Fixed email regex in `PiiMaskingEnricher`
- Fixed `CorrelationId` captured on caller thread
- Fixed `PendingCount` counter arithmetic
- Fixed `DefaultFormatter` safe property lookup
- Fixed `LogBuffer` counter on eviction
- Fixed phone number masking for `(555) 123-4567` format

### v1.0.0
- Initial release
