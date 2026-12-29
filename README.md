# SinkSharp

**High-performance structured logging for .NET 9 and .NET 10 — MEL-compatible, async-first, production-grade.**

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)
[![NuGet Downloads](https://img.shields.io/nuget/dt/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

---

## Why SinkSharp?

| Metric | SinkSharp | Serilog | Result |
|---|---|---|---|
| Hot path, 0 properties | 530.5 ns | 3,038.1 ns | **5.7× faster** |
| Hot path, 1 property | 1,102.6 ns | 2,212.0 ns | **2.0× faster** |
| Hot path, 3 properties | 1,457.6 ns | 3,078.9 ns | **2.1× faster** |
| Allocation, 0 properties | 114 B | 161 B | **29% less** |
| Allocation, 1 property | 192 B | 360 B | **47% less** |
| Allocation, 3 properties | 365 B | 472 B | **23% less** |
| Concurrent throughput, 4 threads | 3.893 ms | 12.251 ms | **3.1× faster** |
| Producer scaling, 32 producers | 19.794 ms | 35.701 ms | **1.8× faster** |
| Caller latency, 10ms slow sink (vs plain sync Serilog) | 1.480 µs | 10,095.253 µs | **Caller not blocked** |
| E2E durability, all 9 producer/sink combinations | 0 events lost | — | **Verified zero loss** |

Measured on GitHub Actions CI (AMD EPYC 7763, 2 logical cores / 1 physical core, Ubuntu 26.04.1 LTS), .NET 9.0.23 runtime, BenchmarkDotNet v0.15.8. Comparison vs Serilog's plain buffered file sink unless noted.
See [benchmarks/README.md](benchmarks/README.md) for full methodology and raw numbers.

---

## Packages

| Package | Version | Purpose |
|---|---|---|
| [SinkSharp.Core](src/SinkSharp.Core) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Core.svg)](https://www.nuget.org/packages/SinkSharp.Core) | Core pipeline, enrichers, MEL adapter, appsettings.json MinimumLevel config |
| [SinkSharp.Sinks.Console](src/SinkSharp.Sinks.Console) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Console.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Console) | Coloured structured console output |
| [SinkSharp.Sinks.File](src/SinkSharp.Sinks.File) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.File.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.File) | Rolling JSONL file sink (CLEF format) |
| [SinkSharp.Sinks.Dashboard](src/SinkSharp.Sinks.Dashboard) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard) | Embedded real-time web dashboard |
| [SinkSharp.Sinks.Dashboard.Redis](src/SinkSharp.Sinks.Dashboard.Redis) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Dashboard.Redis.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard.Redis) | Shared, persistent dashboard history on Redis Streams |
| [SinkSharp.Enrichers.Azure](src/SinkSharp.Enrichers.Azure) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Enrichers.Azure.svg)](https://www.nuget.org/packages/SinkSharp.Enrichers.Azure) | Azure context (region, resource group, pod) |
| [SinkSharp.Sinks.OpenTelemetry](src/SinkSharp.Sinks.OpenTelemetry) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.OpenTelemetry.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.OpenTelemetry) | OTLP log export + distributed tracing — Jaeger, Grafana Loki, Datadog, New Relic, Azure Monitor |
| [SinkSharp.Sinks.Slack](src/SinkSharp.Sinks.Slack) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Slack.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Slack) | Push alerting — Slack Incoming Webhook, no OAuth or bot token |
| [SinkSharp.Sinks.MicrosoftTeams](src/SinkSharp.Sinks.MicrosoftTeams) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.MicrosoftTeams.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.MicrosoftTeams) | Push alerting — Teams channel Workflow webhook, Adaptive Card |
| [SinkSharp.Sinks.Kafka](src/SinkSharp.Sinks.Kafka) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Kafka.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Kafka) | Publishes log events as JSON to an Apache Kafka topic, via Confluent.Kafka |
| [SinkSharp.Sinks.NATS](src/SinkSharp.Sinks.NATS) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.NATS.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.NATS) | Publishes log events as JSON to a NATS subject, via NATS.Net, with optional JetStream persistence |
| [SinkSharp.Sinks.AzureMonitor](src/SinkSharp.Sinks.AzureMonitor) | [![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.AzureMonitor.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.AzureMonitor) | Direct log push to Azure Monitor / Log Analytics via a Data Collection Rule |

---

## Quick start

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Console
dotnet add package SinkSharp.Sinks.File
```

```csharp
var logger = SinkSharpBuilder
    .Create()
    .MinimumLevel(LogLevel.Information)
    .MinimumLevelFor("Microsoft", LogLevel.Warning)
    .WithCorrelationId()
    .WithEnvironment("MyApp", "Production")
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs", "MyApp"),  LogLevel.Warning)
    .BuildLogger("MyApp");

logger.LogInformation("Order {OrderId} placed by {Customer}", 42, "alice@example.com");
// alice@example.com → automatically PII-masked
// CorrelationId → captured from AsyncLocal, stamped on every event
```

### ASP.NET Core / MEL integration

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .MinimumLevelFor("Microsoft", LogLevel.Warning)
    .WithCorrelationId()
    .WithEnvironment("MyApp", builder.Environment.EnvironmentName)
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs", "MyApp"),  LogLevel.Warning));

// Web API / Minimal API: reads X-Correlation-Id header, generates if missing,
// sets CorrelationContext (AsyncLocal), writes response header.
// Worker Service / Console App: use CorrelationContext.Use(id) per job instead.
app.UseSinkSharp();
```

---

## Dashboard

SinkSharp includes an embedded real-time log dashboard — free, included with the package, no separate licence required.
Mounts on your existing ASP.NET Core app at the same host and port. No extra process, no extra port.

### Features

- ⚡ Real-time event stream via SignalR WebSocket
- 🕑 Buffer replay — last 500 events shown immediately on connect
- 📜 **v1.1.0** — Load older: page back through history, with level, search and correlation filters applied on the server
- 🗄️ **v1.1.0** — Optional Redis Streams history: shared across pods and preserved across restarts ([SinkSharp.Sinks.Dashboard.Redis](src/SinkSharp.Sinks.Dashboard.Redis))
- 🧭 **v1.1.0** — Focused, chronological view: events listed in time order, with the dashboard's own traffic kept out of the way
- 🔄 **v1.1.0** — Self-healing connection: automatic recovery with a gentle back-off, new events keep appearing on their own while degraded, and the pod's recent events always on hand
- 🩺 **v1.1.0** — `GET {dashboard}/health` and `AddSinkSharpDashboardHealthCheck()`: a reachability check for the history store, independent of whether a dashboard tab is open
- 🔍 Filter by level, service, correlation ID, time range (All / 5m / 30m / 1h)
- 🔎 Full-text search (plain text or regex toggle)
- ★ **v1.0.5** — Pin / bookmark individual events to a sticky `Pinned` section above the log list
- 🏷️ **v1.0.5** — Property filter panel: filter by any structured key/value from the current buffer
- ★ **v1.0.5** — `★ Only` toolbar button: show only pinned events in the main log list
- ⊞ **v1.0.5** — `⊞ Pinned` toolbar button: full-screen pinned view with Unpin all and Back to logs
- 📊 **v1.2.0** — Insights panel: events-by-level donut and events-by-service breakdown, click-to-filter
- 👁 **v1.2.0** — Saved views: built-in presets plus your own saved filter combinations
- 🔔 **v1.2.0** — Browser alert rule: threshold-based browser notification on the live event stream
- ⏱️ **v1.2.0** — Custom time range: explicit From/To picker alongside the quick-filter buttons
- 🔍 **v1.2.0** — Show context: jump from any event to its chronological neighbors
- 📋 Properties tab, stack trace tab, JSON copy, CSV export (UTF-8 BOM)
- 📊 Queue stats — pending / processed / dropped (polled every 2s)
- 🔁 Reconnect indicator — shows retry count during SignalR reconnect
- 🌙 Dark / light theme toggle
- 🔗 Copy correlation ID to clipboard — ⧉ button in detail panel
- 🔗 Shareable URL with active filters
- 🔐 Auth: bearer JWT, named policy, shared token, IP allowlist, Basic auth

### Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Dashboard
```

### Option 1 — Web API / Minimal API (same host, same port)

```csharp
DashboardSink dashSink = null!;

builder.Services.AddSinkSharp(options => options
    .WithDashboard(out dashSink)
    .WriteTo(new ColoredConsoleSink(),              LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs", "MyApp"),  LogLevel.Warning));

builder.Services.AddSinkSharpDashboard(dashSink);

var app = builder.Build();
app.UseSinkSharpDashboard("/sinksharp/dashboard");
// → https://localhost:5001/sinksharp/dashboard
```

### Option 2 — Worker Service / Console App

```csharp
var builder = SinkSharpBuilder.Create()
    .WithDashboard(out var dashSink)
    .WriteTo(new ColoredConsoleSink());

var logger    = builder.BuildLogger("MyApp");
var dashboard = new DashboardServer(dashSink, port: 5341, queue: builder.GetQueue());
await dashboard.StartAsync();
// → http://localhost:5341
```

### Option 3 — Multi-pod / Kubernetes (Redis backplane)

```csharp
builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    signalR.AddStackExchangeRedis(
        builder.Configuration["Redis:ConnectionString"],
        options => options.Configuration.ChannelPrefix =
            StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));

app.UseSinkSharpDashboard("/sinksharp/dashboard"); // unchanged
```

### Option 4 — Multi-pod with shared, persistent history (Redis Streams)

```bash
dotnet add package SinkSharp.Sinks.Dashboard.Redis
```

```csharp
var redis = builder.Configuration["Redis:ConnectionString"];

builder.Services.AddSinkSharpDashboardRedis(dashSink,
    signalR => signalR.AddStackExchangeRedis(redis),                                // live stream across pods
    streams => { streams.ConnectionString = redis; streams.RetentionDays = 7; });   // history across pods and restarts

app.UseSinkSharpDashboard("/sinksharp/dashboard"); // unchanged
```

Open the dashboard on any pod and it replays the recent events of every pod; **Load older** pages further back.

| Setup | History on connect | After a restart | Requires |
|---|---|---|---|
| Option 1 / 2 | This instance's recent events | Starts fresh | — |
| Option 3 | This pod's recent events, live stream from every pod | Starts fresh | Redis |
| Option 4 | Recent events from every pod | Preserved | Redis 5.0+ |

---

## Architecture

```
Caller thread (your code)
    │
    ▼ Log()  ← returns immediately, caller never blocks (~530 ns, 0 properties)
    │   Captures CorrelationId + any registered HttpContext-dependent values
    │   (RequestId, UserContext, RequestPath, ElapsedTime) HERE, on this thread —
    │   AsyncLocal/HttpContext aren't visible once control moves to the drainer
    │
Striped async channel queue (1 channel per CPU core, max 16; a single
channel on a 2-core-or-smaller machine — see "Queue capacity" below)
    │   Bounded (DropOldest) for Info / Debug / Warn
    │   Unbounded for Error / Critical — never dropped
    │
    ▼ Background drainer (thread pool)
SinkSharp pipeline
    ├── Enrichers (Environment, PII masking, Azure context, custom enrichers)
    ├── Formatter (message template rendering)
    └── Sinks (Console, File, Dashboard — all called on drainer thread)
```

**Key properties:**
- Zero lock contention on the hot path — caller enqueues and returns immediately
- CorrelationId captured on caller thread — AsyncLocal invisible on drainer thread
- Object pooling — LogEvent objects reused across calls, reducing GC pressure
- MessageTemplate cached after first parse — zero repeated parsing cost
- Sampler runs inside `IsEnabled()` — dropped events cost nothing (no allocation)

### Queue capacity & backpressure

`QueueCapacity` (default 50,000) bounds the Info/Debug/Warn channel. **Error and
Critical events bypass it entirely** — they use a separate unbounded channel and
are never dropped, no matter how full the rest of the queue gets.

The queue is striped across CPU cores (one per core, up to 16; a single
stripe on a 2-core-or-smaller machine) so producer threads never contend on
a single channel. As of 1.0.11, `QueueCapacity` is a single shared budget
gated by one occupancy counter across all stripes — not split per stripe —
so whichever stripe(s) actually receive traffic can use the whole budget,
even under an uneven burst concentrated on just a few of them. (Earlier
versions split capacity evenly per stripe instead; see the CHANGELOG for
what changed.) A floor of 1,000 applies to the total configured capacity,
not per stripe.

```csharp
.QueueCapacity(250_000)   // the full budget shared across all stripes
```

Dropped events always increment `TotalDropped` — nothing is lost silently or
double-counted — and are returned to the internal object pool rather than left
for the GC. Wire `TotalDropped` into your monitoring so a too-tight capacity
shows up as a metric in production, not a surprise:

```csharp
var dropped = sinkSharpQueue.TotalDropped; // expose via your health check / metrics sink
```

---

## Configuration reference

```csharp
builder.Services.AddSinkSharp(options => options

    // Minimum level for all loggers
    .MinimumLevel(LogLevel.Information)

    // Override level for a specific category (exact match or dot boundary)
    .MinimumLevelFor("Microsoft.AspNetCore", LogLevel.Warning)
    .MinimumLevelFor("System", LogLevel.Error)

    // Or bind minimum levels from appsettings.json instead (v1.1.0) — whichever call
    // runs last in the chain wins for a given category, so this can precede or follow
    // the code-based calls above
    // .ReadFrom(builder.Configuration)

    // Sampling (v1.0.9) — drop Debug / Info before enqueue to reduce noise at scale
    // Warning / Error / Critical are never sampled; always pass through
    .WithSampling(rate: 0.10, maxLevel: LogLevel.Debug)   // keep 10% of Debug
    .WithSampling(new SamplingOptions                      // per-level rates
    {
        [LogLevel.Debug]       = 0.10,
        [LogLevel.Information] = 0.50,
    })

    // Built-in enrichers — all project types
    .WithCorrelationId()                          // AsyncLocal correlation ID
    .WithEnvironment("MyApp", "Production")       // AppName, Environment, MachineName
    .WithMachineName()                            // MachineName only
    .WithPiiMasking()                             // email / phone / card / SSN masking

    // HTTP context enrichers — Web API / Minimal API only
    // Option A: fluent builder (no accessor argument — resolved from DI automatically)
    .WithUserContext()                             // UserId (sub), UserName (name), UserRole (role)
    .WithUserContext(claims: ["userId", "role", "tenant"])  // custom JWT claim types

    // Option B: DI registration (equivalent to Option A)
    // builder.Services.AddSinkSharpRequestId();
    // builder.Services.AddSinkSharpRequestPath();
    // builder.Services.AddSinkSharpElapsedTime();
    // builder.Services.AddSinkSharpUserContext(claims: ["userId", "role", "tenant"]);

    // Azure enricher — requires SinkSharp.Enrichers.Azure package
    .WithAzureContext()                           // AzureRegion, ResourceGroup, Slot, Pod, etc.

    // Fixed property on every event — captured once at registration (v1.2.0)
    .WithProperty("Application", "AppName.Api")

    // Event filter — drops events before enqueue, zero allocation for dropped events
    .Filter(e => !e.MessageTemplate.Contains("health"))
    .Filter(e => e.Level >= LogLevel.Warning || e.Category.StartsWith("MyApp"))

    // Conditional enrichment — enricher only runs when predicate is true
    .WithEnricher(new MyEnricher(), when: e => e.Level >= LogLevel.Warning)

    // Sinks with per-sink minimum level
    .WriteTo(new ColoredConsoleSink(),                   LogLevel.Debug)
    .WriteTo(new RollingFileSink("logs", "AppName.Api"), LogLevel.Warning)
    .WithDashboard(out dashSink,                         LogLevel.Information)
);

// AddHttpContextAccessor is required for all HTTP context enrichers
builder.Services.AddHttpContextAccessor();

// These are only needed if you did NOT use .WithUserContext() / WithRequestId() etc. above
// builder.Services.AddSinkSharpRequestId();
// builder.Services.AddSinkSharpRequestPath();
// builder.Services.AddSinkSharpElapsedTime();
// builder.Services.AddSinkSharpUserContext(claims: ["userId", "role", "tenant"]);

// Web API / Minimal API: X-Correlation-Id header lifecycle + ElapsedTime stopwatch
app.UseSinkSharp();

// One structured summary line per request — method, path, status, elapsed time (v1.2.0)
app.UseSinkSharpRequestLogging(opts =>
{
    opts.EnrichDiagnosticContext = (diag, httpCtx) =>
        diag.Set("TraceId", httpCtx.TraceIdentifier);
});

// Ambient properties for a block of related log calls (shipped earlier, documented v1.2.0)
// PushProperty is on ISinkSharpLogger, not the plain ILogger<T> that DI injects by
// default — grab it via ILoggerFactory instead (see "Ambient properties" in the
// Core README for why, and the non-DI shortcut when you already hold an ISinkSharpLogger):
var requestLogger = (ISinkSharpLogger)loggerFactory.CreateLogger("Orders");
using (requestLogger.PushProperty("TenantId", tenantId))
{
    requestLogger.LogInformation("Processing order {OrderId}", orderId); // carries TenantId automatically
}

// Dynamic level at runtime — no restart needed
SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.Debug);  // enable debug temporarily
SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None);   // restore startup level
```

See [SinkSharp.RequestLoggingSample](samples/SinkSharp.RequestLoggingSample) for a runnable example of `.WithProperty`, `UseSinkSharpRequestLogging`, and `PushProperty` together.

### appsettings.json — MinimumLevel only (v1.1.0)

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
builder.Services.AddSinkSharp(options => options.ReadFrom(builder.Configuration));
```

Deliberately scoped to `MinimumLevel` only — the one piece of config most teams actually need to change without a redeploy. Sinks, enrichers and sampling stay code-only via the fluent builder above. See [SinkSharp.Core](src/SinkSharp.Core#configuration-appsettingsjson) for the full reference.

### Correlation ID — correct usage per project type

```csharp
// ── Web API / Minimal API ────────────────────────────────────────────────────
// One line in Program.cs after Build().
// Reads X-Correlation-Id header, generates if missing, sets AsyncLocal,
// starts Stopwatch for ElapsedTime enricher, writes response header.
app.UseSinkSharp();

// ── Worker Service / Console App / Background Job ────────────────────────────
// No HTTP pipeline — set CorrelationContext manually per job or operation.
// AsyncLocal flows through every await boundary automatically.
using var _ = CorrelationContext.Use(Guid.NewGuid().ToString("N")[..12]);
// Every logger.Log*() inside this using block gets the CorrelationId.
```

---

## Samples

| Sample | What it shows |
|---|---|
| [SinkSharp.AdvancedEnricherSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.AdvancedEnricherSample) | Sampling, custom claims, filter, conditional enrichment, runtime level |
| [SinkSharp.Sample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.Sample) | Console app, no DI |
| [SinkSharp.WebApiSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.WebApiSample) | Web API with MEL |
| [SinkSharp.WorkerSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.WorkerSample) | Background Worker |
| [SinkSharp.MinimalApiSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.MinimalApiSample) | Minimal API |
| [SinkSharp.MultiPodSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.MultiPodSample) | Redis multi-pod + all auth options |
| [SinkSharp.AzureSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.AzureSample) | Azure context enricher + AKS deploy |
| [SinkSharp.DashboardAuthSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.DashboardAuthSample) | All dashboard auth modes with working code |
| [SinkSharp.MultiSinkSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.MultiSinkSample) | Console + File + Dashboard |
| [SinkSharp.CustomSinkSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.CustomSinkSample) | Custom sink implementation |
| [SinkSharp.CustomEnricherSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.CustomEnricherSample) | Custom enricher |
| [SinkSharp.HealthCheckSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.HealthCheckSample) | ASP.NET health check integration |
| [SinkSharp.ScopedLoggingSample](https://github.com/SinkSharp/SinkSharp-Logging-Samples/tree/main/SinkSharp.ScopedLoggingSample) | Scoped logging with ILogger |

Full runnable samples: [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples)


---

## OpenTelemetry — OTLP export + distributed tracing

Ship logs and distributed traces to any OpenTelemetry backend — Jaeger, Grafana Loki, Datadog, New Relic, Honeycomb, Azure Monitor — with one package and a single config object. No OpenTelemetry SDK wiring required for log export.

```bash
dotnet add package SinkSharp.Sinks.OpenTelemetry
```

```csharp
var otlpOptions = new OtlpLogSinkOptions
{
    Endpoint              = new Uri("http://localhost:4317"),
    Protocol              = OtlpProtocol.Grpc,
    ServiceName           = "MyApp",
    ServiceVersion        = "1.0.0",
    DeploymentEnvironment = env,
};

builder.Services.AddSinkSharp(options => options
    .WithCorrelationId()
    .WithEnvironment("MyApp", env)
    .WithPiiMasking()                                  // masked before OTLP export
    .WriteTo(new ColoredConsoleSink(), LogLevel.Debug)
    .WriteTo(new OtlpLogSink(otlpOptions), LogLevel.Information));

builder.Services.AddSinkSharpTracing(otlpOptions, tracing => tracing
    .AddAspNetCoreInstrumentation(o => o.RecordException = true)
    .AddHttpClientInstrumentation()
    .AddOtlpExporter(o =>
    {
        o.Endpoint = otlpOptions.Endpoint;
        o.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.Grpc;
    }));
```

Every log record arrives at your backend carrying `CorrelationId`, `UserId`, `RequestPath`, `ElapsedMs`, `Environment`, and `MachineName` as structured OTel attributes — stamped in-process before export. PII masking runs before the sink sees the event, so sensitive data never leaves the application. Ready to query in Grafana, Jaeger, or Datadog without any additional configuration.

As of v1.0.3, the binary Protobuf writer builds each OTLP message in a pooled `ArrayPool<byte>` buffer instead of a `List<byte>` copied to a throwaway array at every nesting level — fewer allocations per flush, same wire format.

See [SinkSharp.Sinks.OpenTelemetry](src/SinkSharp.Sinks.OpenTelemetry) for the full reference and [SinkSharp.OpenTelemetrySample](samples/SinkSharp.OpenTelemetrySample) for a working Docker Compose setup.

---

## Alerting — Slack / Teams

Push notifications for the handful of events someone needs to see right now, alongside the Dashboard's pull model for browsing everything. Two thin sinks, no OAuth, no bot token — just a webhook URL. Pair either with a per-sink minimum level so only Error/Critical reaches the channel.

```bash
dotnet add package SinkSharp.Sinks.Slack
dotnet add package SinkSharp.Sinks.MicrosoftTeams
```

```csharp
builder.Services.AddSinkSharp(options => options
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new SlackWebhookSink(new SlackWebhookSinkOptions
    {
        WebhookUrl = builder.Configuration["Slack:WebhookUrl"]!,
    }), LogLevel.Error)
    .WriteTo(new TeamsWebhookSink(new TeamsWebhookSinkOptions
    {
        WebhookUrl = builder.Configuration["Teams:WebhookUrl"]!,
    }), LogLevel.Error));
```

Each message carries a level badge, the rendered message, category/timestamp/correlation-id fields, and the exception as a code block (Slack) or monospace block (Teams). The Teams sink targets the current channel **Workflow** webhook — today's supported way to post into a channel.

See [SinkSharp.Sinks.Slack](src/SinkSharp.Sinks.Slack) and [SinkSharp.Sinks.MicrosoftTeams](src/SinkSharp.Sinks.MicrosoftTeams) for the full reference, and [SinkSharp.WebhookAlertSample](samples/SinkSharp.WebhookAlertSample) for a runnable example against a real webhook.

---

## Kafka — stream logs to a topic

The only SinkSharp package with an external dependency — publishes every log event as JSON to an Apache Kafka topic via the official `Confluent.Kafka` client, for teams routing logs to a downstream consumer (a stream processor, a search index, another service) rather than just browsing them in the Dashboard.

```bash
dotnet add package SinkSharp.Sinks.Kafka
```

```csharp
builder.Services.AddSinkSharp(options => options
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new KafkaLogSink(new KafkaLogSinkOptions
    {
        BootstrapServers = "broker1:9092,broker2:9092",
        Topic = "myapp-logs",
    })));
```

Same CLEF-like JSON shape as the File sink, per-event partition key defaulting to `CorrelationId`, first-class SASL/SSL properties for secured clusters, native Kafka message headers, trace-context correlation (`trace.id`/`span.id`), a `TestConnectionAsync()` startup check, and a `MaxMessageBytes` guard that truncates or drops oversized fields instead of failing the produce.

**The options that actually matter for production:**

- **Typed durability levels** — pick `Strongest`, `LeaderOnly`, or `FireAndForget` by name, instead of memorizing raw acknowledgment values
- **Built-in partition-key strategy** — route by a custom key, or let it fall back automatically to the active correlation ID or trace ID, so related events land on the same partition with zero extra wiring
- **Trace correlation out of the box** — `trace.id`/`span.id` ride along on every message automatically whenever there's an active distributed trace, so your Kafka logs connect straight into the rest of your observability stack
- **Real diagnostic visibility** — `OnError`/`OnLog` hooks surface the producer's actual connection, broker, and delivery lifecycle, not just swallowed exceptions
- **Typed security for every real-world setup** — mTLS, SASL_SSL, and SASL_PLAINTEXT are first-class configuration options, not something you assemble from a generic settings dictionary
- **Two escape hatches, not one** — `AdditionalConfig` for any advanced setting not yet exposed as a typed option, and a fully bring-your-own, externally-owned producer for complete control when you need it
- **Graceful handling of oversized payloads** — an oversized property is dropped individually with the rest of the message intact, instead of failing the whole log event
- **Works in Native AOT–published apps** — JSON serialization doesn't rely on reflection

See [SinkSharp.Sinks.Kafka](src/SinkSharp.Sinks.Kafka) for the full reference, and [SinkSharp.KafkaSample](samples/SinkSharp.KafkaSample) for a runnable example against a local Docker broker.

---

## NATS — stream logs to a subject

Alongside `SinkSharp.Sinks.Kafka`, the second SinkSharp package with an external dependency — publishes every log event as JSON to a NATS subject via the official `NATS.Net` client, with an optional JetStream mode for persisted, acknowledged delivery.

```bash
dotnet add package SinkSharp.Sinks.NATS
```

```csharp
builder.Services.AddSinkSharp(options => options
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new NatsLogSink(new NatsLogSinkOptions
    {
        Url = "nats://localhost:4222",
        SubjectName = "myapp.logs",
    })));
```

Same CLEF-like JSON shape as the File and Kafka sinks, a fixed subject by default with an optional per-event selector for dynamic routing, first-class auth/TLS properties for secured servers, native NATS message headers, trace-context correlation (`trace.id`/`span.id`), a `TestConnectionAsync()` startup check, and a `MaxPayloadBytes` guard that truncates or drops oversized fields instead of failing the publish.

**The options that actually matter for production:**

- **Typed delivery modes** — pick `Core` (fire-and-forget, fastest) or `JetStream` (persisted, acknowledged, deduplicated) by name, instead of assembling the distinction yourself
- **Fixed subject by default, per-event selector when you need it** — `SubjectName` covers the common single-subject setup; supply `Subject` instead (or alongside) for per-category, per-tenant, or otherwise dynamic routing, with zero extra wiring
- **Trace correlation out of the box** — `trace.id`/`span.id` ride along on every message automatically whenever there's an active distributed trace, the same convention `SinkSharp.Sinks.Kafka` and `SinkSharp.Sinks.OpenTelemetry` use
- **JetStream deduplication** — a configurable message-ID selector (defaults to the event ID) sent as the standard `Nats-Msg-Id` header, so a repeat within the stream's dedup window is rejected by the server instead of stored twice
- **Typed security for every real-world setup** — token, username/password, NKey, and JWT-credentials-file authentication, plus TLS (including mutual TLS), are first-class configuration options, not something you assemble from a generic settings object
- **Two escape hatches, not one** — `AdditionalConfig` for any advanced client setting not yet exposed as a typed option, and a fully bring-your-own, externally-owned connection for complete control when you need it
- **Graceful handling of oversized payloads** — an oversized property is dropped individually with the rest of the message intact, instead of failing the whole log event
- **Works in Native AOT–published apps** — JSON serialization doesn't rely on reflection

See [SinkSharp.Sinks.NATS](src/SinkSharp.Sinks.NATS) for the full reference.

---


## Azure Monitor — direct DCR push

Pushes log events straight to a Log Analytics workspace via a Data Collection Rule (DCR), using the official Azure Monitor Logs Ingestion API — no Log Analytics agent, no Event Hub or storage account in between, and no dependency on the legacy HTTP Data Collector API.

```bash
dotnet add package SinkSharp.Sinks.AzureMonitor
```

```csharp
builder.Services.AddSinkSharp(options => options
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new AzureMonitorSink(new AzureMonitorSinkOptions
    {
        Endpoint             = new Uri("https://my-dce-xxxx.eastus-1.ingest.monitor.azure.com"),
        DataCollectionRuleId = "dcr-0123456789abcdef0123456789abcdef",
        StreamName           = "Custom-SinkSharpLogs_CL",
        // Credential defaults to DefaultAzureCredential() — managed identity in Azure,
        // your own Azure CLI/Visual Studio login locally.
    })));
```

Needs a one-time Azure setup — a Log Analytics workspace, a custom table, a Data Collection Endpoint, and a DCR tying them together — before the first event lands. Flat JSON row per event (`TimeGenerated`, `Level`, `Message`, `Category`, `CorrelationId`, `TraceId`, `SpanId`, `Exception`, `Properties`), batched locally the same way `SinkSharp.Sinks.OpenTelemetry`'s OTLP sink is (`BatchSize`/`FlushInterval`, Error/Critical flush immediately), with a bring-your-own `LogsIngestionClient` escape hatch for a custom retry policy or a sovereign-cloud audience.

See [SinkSharp.Sinks.AzureMonitor](src/SinkSharp.Sinks.AzureMonitor) for the full reference, including the exact table schema this sink's JSON shape assumes and how to authenticate with a managed identity in production.

---

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
