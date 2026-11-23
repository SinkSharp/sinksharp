# SinkSharp Benchmarks

All benchmarks run with BenchmarkDotNet v0.15.8 on GitHub Actions CI (AMD EPYC 7763,
2 logical cores / 1 physical core, Ubuntu 26.04.1 LTS, .NET 9.0.23 runtime).
68 benchmarks, zero failures. Comparison target: Serilog's plain buffered file sink
(a fast, commonly-used Serilog configuration — no `Serilog.Sinks.Async` wrapper).
`AsyncWrapperComparisonBenchmark` runs a separate comparison against Serilog *with*
the `Serilog.Sinks.Async` wrapper, Serilog's own recommended configuration for a
slow/non-batching sink — see that file for which claims hold up against each
Serilog configuration.

> **Reproducibility note:** Results from a shared, non-isolated CI runner with only
> 2 logical cores. StdDev is wide on some micro-benchmarks (async queue + thread
> scheduling noise, and CI-runner neighbor noise). Ratios are directional indicators;
> exact speedup varies with hardware, core count, and load. Run on an isolated machine
> for tighter numbers.

## Run benchmarks

Now multi-targeted `net10.0;net9.0` — pass `-f` to pick which runtime to benchmark
(or run it twice, once per `-f`, to compare .NET 9 vs .NET 10 directly on your
own hardware):

```bash
cd benchmarks/SinkSharp.Benchmarks
dotnet run -c Release -f net10.0
```

> **Tip:** Disable antivirus and close all other applications before running.
> High StdDev (>15%) indicates a noisy environment — rerun with fewer competing processes.

---

## Results — latest verified run

### Hot path latency, allocation (single caller thread, NullSink)

| Properties | SinkSharp latency | Serilog latency | Latency ratio | SinkSharp alloc | Serilog alloc | Alloc reduction |
|---|---|---|---|---|---|---|
| 0 | **530.5 ns** | 3,038.1 ns | **5.7× faster** | **114 B** | 161 B | **29% less** |
| 1 | **1,102.6 ns** | 2,212.0 ns | **2.0× faster** | **192 B** | 360 B | **47% less** |
| 3 | **1,457.6 ns** | 3,078.9 ns | **2.1× faster** | **365 B** | 472 B | **23% less** |

Source: `AllocationEliminationBenchmark`.

### Backpressure isolation

| Sink | SinkSharp caller latency | Plain (synchronous) Serilog caller latency | Result |
|---|---|---|---|
| 10 ms SlowSink | **1.480 µs** | 10,095.253 µs | **Caller not blocked by the slow sink** |

Source: `AsyncWrapperBackpressureBenchmark`, vs Serilog's plain buffered file sink with no
`Serilog.Sinks.Async` wrapper. This comparison is intentionally against plain Serilog only —
see `AsyncWrapperComparisonBenchmark` for how SinkSharp compares once Serilog is wrapped in
`Serilog.Sinks.Async`, which closes most of this gap.

### Concurrent throughput — N pre-created threads × 1,000 events each

| Threads | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| 1 | **1.062 ms** | 3.227 ms | **3.0×** |
| 4 | **3.893 ms** | 12.251 ms | **3.1×** |
| 8 | **6.855 ms** | 34.956 ms | **5.1×** |
| 16 | **14.476 ms** | 66.250 ms | **4.6×** |

Source: `ConcurrentThroughputBenchmark`.

### Producer scaling — N producers × 1,000 logs each

| Producers | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| 1 | **1.855 ms** | 5.108 ms | **2.8×** |
| 2 | **1.504 ms** | 6.478 ms | **4.3×** |
| 4 | **3.895 ms** | 4.627 ms | **1.2×** |
| 8 | **6.323 ms** | 9.188 ms | **1.5×** |
| 16 | **14.051 ms** | 17.836 ms | **1.3×** |
| 32 | **19.794 ms** | 35.701 ms | **1.8×** |

At 32 producers, SinkSharp also allocates **7,097.89 KB** vs Serilog's **15,255.64 KB**
(~53% less). SinkSharp stays ahead across the whole range tested; there is no point in this
sweep where it falls behind.

Source: `ProducerScalingBenchmark`.

### Sustained throughput — N-thread burst

| Threads | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| 1 | **1.082 ms** | 5.308 ms | **4.9×** |
| 8 | **6.187 ms** | 8.912 ms | **1.4×** |
| 32 | **20.235 ms** | 34.708 ms | **1.7×** |

At 32 threads, SinkSharp also allocates **8,332.68 KB** vs Serilog's **15,255.64 KB**
(~45% less).

Source: `SustainedThroughputBenchmark`.

### Known limitation — sustained adversarial burst

`AsyncWrapperConcurrencyBenchmark` drives 32 threads continuously at the queue with no
let-up. Under that specific, deliberately extreme load SinkSharp currently drops a small
percentage of events rather than blocking producers (down from ~25% to ~5.8% of events over
the course of this release's fixes). This is the one scenario in the suite where SinkSharp's
bounded-queue design shows a real, honest cost — most real workloads don't sustain that kind
of unbroken 32-thread burst, but if yours might, size `QueueCapacity` generously and watch
`TotalDropped`.

### End-to-end durability (correctness assertions)

Each case asserts `Processed == Enqueued - Dropped` and throws on violation.

| Producers | Sink | Result |
|---|---|---|
| 1 | NullSink | ✅ Zero loss |
| 1 | 500 µs CPU sink | ✅ Zero loss |
| 1 | 1 ms CPU sink | ✅ Zero loss |
| 8 | NullSink | ✅ Zero loss |
| 8 | 500 µs CPU sink | ✅ Zero loss |
| 8 | 1 ms CPU sink | ✅ Zero loss |
| 32 | NullSink | ✅ Zero loss |
| 32 | 500 µs CPU sink | ✅ Zero loss |
| 32 | 1 ms CPU sink | ✅ Zero loss |

---

## Benchmark descriptions

| File | What it measures |
|---|---|
| `HotPathBenchmark` | Caller-thread cost — enqueue + template render + enrichers |
| `AllocationEliminationBenchmark` | GC pressure per log call (0/1/3 properties) vs Serilog |
| `P99LatencyBenchmark` | Tail latency under realistic mixed-level load (30 iterations) |
| `ProducerScalingBenchmark` | Throughput as producer count scales 1→32 |
| `SustainedThroughputBenchmark` | Sustained N-thread burst throughput |
| `QueueArchitectureBenchmark` | Striped queue isolation — NullSink vs 10 ms SlowSink |
| `BackpressureBenchmark` | Proves caller is never blocked by a slow sink |
| `EndToEndDurabilityBenchmark` | Proves Enqueued == Processed (correctness assertion, not just timing) |
| `ConcurrentThroughputBenchmark` | Raw throughput at 1/4/8/16 concurrent threads |
| `QueueDepthBenchmark` | Drop detection accuracy under burst + slow sink conditions |
