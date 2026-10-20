# SinkSharp.Core

Fast structured logging pipeline for .NET 9.

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)

---

## Installation

```bash
dotnet add package SinkSharp.Core --version 1.0.5
```

---

## Quick start

```csharp
var builder = SinkSharpBuilder.Create()
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new RollingFileSink("logs/app.jsonl"));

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
    .WithCorrelationId()       // captures CorrelationId from AsyncLocal on caller thread
    .WithPiiMasking()          // masks email, credit card, SSN, phone in all events
    .WithEnvironment("MyApp", "Production")  // stamps AppName, Environment, MachineName
    .WithAzureContext()        // stamps Azure App Service / AKS context
    // HTTP context enrichers — Web API / Minimal API only.
    // Silently skip when HttpContext is null (Worker Service, Console App, background jobs).
    .WithRequestId(accessor)   // stamps RequestId from HttpContext.TraceIdentifier
    .WithUserContext(accessor)  // stamps UserId, UserName, UserRole from ClaimsPrincipal (authenticated requests only)
    .WriteTo(new ColoredConsoleSink()));

// One-line correlation middleware — Web API / Minimal API only.
// Worker Service / Console App: use CorrelationContext.Use(id) directly in your code.
app.UseSinkSharp();
```

---

## Performance

Benchmarks run on .NET 9.0.20, Windows 11, 8-core machine.

| Metric | SinkSharp | Serilog | Result |
|---|---|---|---|
| Hot path no enrichers | **435 ns** | 1,742 ns | 4.0× faster |
| Hot path all enrichers | **473 ns** | 1,742 ns | 3.7× faster |
| P99 mixed load | **444 ns** | 2,009 ns | 4.5× faster |
| Allocation 3 props | **412 B** | 473 B | 13% less |
| Lock contentions 32 threads | **0** | 207 | Zero vs 207 |
| Sustained 8 threads | **2,522 μs** | 4,371 μs | 1.7× faster |

---

## Architecture

- Striped async channel queue — one channel per CPU core (max 16)
- Bounded `DropOldest` for Info/Debug/Warn; unbounded for Error/Critical — critical events are never dropped
- Background drainer thread — caller enqueues and returns in ~150ns
- LogEvent object pool — reduced allocation and GC pressure under sustained load
- `MessageTemplate` parsed and cached on first use

---

## Release notes

### v1.0.5
- Added `WithRequestId(accessor)` — stamps `RequestId` from `HttpContext.TraceIdentifier`
- Added `WithUserContext(accessor)` — stamps `UserId`, `UserName`, `UserRole` from `ClaimsPrincipal`; safe for anonymous endpoints
- Added `app.UseSinkSharp()` — one-line `X-Correlation-Id` middleware replacing the manual middleware block
- Added `WriteTo(sink, minLevel)` — per-sink minimum log level independent of global minimum
- Added `AddSinkSharpRequestId()` and `AddSinkSharpUserContext()` DI helpers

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
