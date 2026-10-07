# SinkSharp.Core

High-performance structured logging for .NET 9. Drop-in `ILogger<T>` replacement with a striped async channel queue, MessageTemplate caching, object pooling, PII masking, and correlation ID propagation.

## Quick start

```csharp
var logger = SinkSharpBuilder
    .Create()
    .MinimumLevel(LogLevel.Information)
    .WithCorrelationId()
    .WithEnvironment("MyApp", "Production")
    .WithPiiMasking()
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new RollingFileSink("logs", "MyApp"))
    .BuildLogger("MyApp.OrderService");

logger.Log(LogLevel.Information, "Order {Id} placed", orderId);
```

## ASP.NET Core

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .MinimumLevelFor("Microsoft", LogLevel.Warning)
    .WithCorrelationId()
    .WithEnvironment(appName, env)
    .WriteTo(new ColoredConsoleSink()));
```

With health check:

```csharp
builder.Services.AddSinkSharpWithHealth(options => options ...);
app.MapHealthChecks("/health");
```

## Performance

| Metric | Value |
|---|---|
| Hot path latency | ~500ns |
| Allocation (0 props) | 92 B |
| vs Serilog | 2.7×–4.2× faster |
| Lock contentions (32 threads) | 891× less |

## Packages

| Package | Purpose |
|---|---|
| `SinkSharp.Core` | This package — queue, pipeline, MEL integration |
| `SinkSharp.Sinks.Console` | Coloured console output |
| `SinkSharp.Sinks.File` | Rolling daily JSONL files |
| `SinkSharp.Sinks.Dashboard` | Real-time localhost dashboard |
| `SinkSharp.Enrichers.Azure` | Azure region, slot, pod context |

[GitHub](https://github.com/prabhu/sinksharp) · MIT licence
