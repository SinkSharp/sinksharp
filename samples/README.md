# SinkSharp Samples

Three complete integration examples covering every C# app type.

## Quick start

```bash
# Install packages (once published to NuGet)
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Console
dotnet add package SinkSharp.Sinks.File
dotnet add package SinkSharp.Sinks.Dashboard
```

---

## Example 1 — Web API / Minimal API

Dashboard mounts on the **same host and port** as your API — no extra port, no extra server. Works exactly like Swagger UI.

```bash
cd SinkSharp.WebApiSample
dotnet run
```

| Route | Description |
|---|---|
| `https://localhost:5001/` | API root |
| `https://localhost:5001/orders` | Sample orders endpoint |
| `https://localhost:5001/sinksharp/dashboard` | Live log dashboard |
| `https://localhost:5001/health` | Health check |

**Key lines:**
```csharp
builder.Services.AddSinkSharpDashboard(dashSink);      // register
app.UseSinkSharpDashboard("/sinksharp/dashboard");     // mount
```

---

## Example 2 — Worker Service

Dashboard runs on its **own port** — Worker Services have no HTTP pipeline.

```bash
cd SinkSharp.WorkerSample
dotnet run
```

| URL | Description |
|---|---|
| `http://localhost:5341` | Live log dashboard |
| `http://localhost:5341/stats` | Queue stats JSON |

**Key lines:**
```csharp
var dashboard = new DashboardServer(dashSink, port: 5341);
await dashboard.StartAsync();
```

---

## Example 3 — Console App

Same as Worker — dashboard on its own port, no DI needed.

```bash
cd SinkSharp.Sample
dotnet run
```

| URL | Description |
|---|---|
| `http://localhost:5341` | Live log dashboard |

**Key lines:**
```csharp
var logger = SinkSharpBuilder.Create()
    .WithDashboard(out var dashSink)
    .BuildLogger("MyApp");

var dashboard = new DashboardServer(dashSink, port: 5341);
await dashboard.StartAsync();
```

---

## What all three show

- Structured logging with properties
- Correlation ID propagation
- PII masking (`user@example.com` → `***@***.***`)
- Per-category log level overrides
- Rolling file output
- Real-time dashboard with live event stream

## NuGet packages

| Package | Description |
|---|---|
| `SinkSharp.Core` | Queue, pipeline, builder, MEL integration |
| `SinkSharp.Sinks.Console` | Coloured console output |
| `SinkSharp.Sinks.File` | Rolling daily JSONL files |
| `SinkSharp.Sinks.Dashboard` | Real-time dashboard |
| `SinkSharp.Enrichers.Azure` | Azure region, slot, pod name |
