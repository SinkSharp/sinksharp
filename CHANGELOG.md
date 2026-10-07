# Changelog

## [1.0.0] — 2026-10-06

### Initial release

**Core**
- Striped async channel queue (one channel per CPU core) — eliminates producer lock contention
- `MessageTemplate` caching — zero parse cost after first call per unique template
- `LogEvent` object pool — reduced GC pressure under sustained load
- Two-channel design: bounded for Info/Debug/Warn (DropOldest), unbounded for Error/Critical (never dropped)
- MEL `ILogger<T>` compatible — no application code changes needed

**Enrichers**
- `WithCorrelationId()` — propagates correlation ID via `AsyncLocal`, set from middleware
- `WithEnvironment(appName, env)` — adds app name, environment, machine name to every event
- `WithPiiMasking()` — masks emails, credit card numbers, SSNs, phone numbers in properties and rendered message
- Per-category minimum level overrides via `MinimumLevelFor(prefix, level)`

**Sinks**
- `ColoredConsoleSink` — ANSI-coloured structured output
- `RollingFileSink` — daily rolling JSONL files (Compact Log Event Format compatible)
- `DashboardSink` — embedded Kestrel + SignalR real-time dashboard at localhost:5341 (preview)

**Integration**
- `AddSinkSharp()` — one-call DI registration, drains on shutdown
- `AddSinkSharpWithHealth()` — includes ASP.NET Core health check
- `SinkSharpHealthCheck` — Healthy/Degraded/Unhealthy based on queue pressure
- `AzureContextEnricher` — region, resource group, slot name, pod name

**Performance** (vs Serilog, .NET 9.0.16 Windows 11 X64)
- 2.7×–4.2× lower hot-path latency
- 43% less allocation at 0 properties
- 754× fewer lock contentions at 32 concurrent producers
- `Enqueued == Processed` verified end-to-end
