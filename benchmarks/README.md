# SinkSharp Benchmarks

All benchmarks run with BenchmarkDotNet v0.14.0, .NET 9.0.20, Windows 11 X64 RyuJIT AVX2.
68 benchmarks, zero failures. Comparison target: Serilog's plain buffered file sink
(a fast, commonly-used Serilog configuration — no `Serilog.Sinks.Async` wrapper).
`AsyncWrapperComparisonBenchmark` runs a separate comparison against Serilog *with*
the `Serilog.Sinks.Async` wrapper, Serilog's own recommended configuration for a
slow/non-batching sink — see that file for which claims hold up against each
Serilog configuration.

> **Reproducibility note:** Results from a non-isolated Windows machine. StdDev is wide on
> some micro-benchmarks (async queue + thread scheduling noise). Ratios are directional
> indicators; exact speedup varies with hardware and OS load. Run on an isolated machine
> for tighter numbers.

## Run benchmarks

```bash
cd benchmarks/SinkSharp.Benchmarks
dotnet run -c Release
```

> **Tip:** Disable antivirus and close all other applications before running.
> High StdDev (>15%) indicates a noisy environment — rerun with fewer competing processes.

---

## Results — v1.0.8

### Hot path latency (single caller thread)

| Benchmark | SinkSharp | Serilog buffered | Ratio |
|---|---|---|---|
| No enrichers | **843 ns** | 2,672 ns | **3.2× faster** |
| CorrelationId enricher | **886 ns** | 2,672 ns | **3.0× faster** |
| All enrichers (Correlation + Env + PII) | **795 ns** | 2,672 ns | **3.4× faster** |
| Error → critical channel | **835 ns** | 2,672 ns | **3.2× faster** |
| IsEnabled fast-exit (below min level) | **6 ns / 0 B** | — | — |

### Allocation per log call

| Props | SinkSharp | Serilog | Result |
|---|---|---|---|
| 0 props | **80 B** | 161 B | **50% less** |
| 1 prop | **299 B** | 361 B | **17% less** |
| 3 props | **341 B** | 473 B | **28% less** |

Note: at 0 properties SinkSharp allocates less because it skips property boxing entirely.
At 1+ properties, structured property capture requires allocation on both frameworks;
SinkSharp's advantage narrows but is still measurable.

### Tail latency — mixed load (80% Info / 15% Warn / 5% Error)

Measured via `P99LatencyBenchmark` — named for what it targets, but reporting
Mean/P95/Max here: BenchmarkDotNet has no built-in P99 percentile column (only
fixed presets up to P95, then P100), so there's no true P99 row below.

| | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| Mean | **1.33 µs** | 2.82 µs | **2.1× faster** |
| P95 | **1.82 µs** | 3.70 µs | **2.0× lower tail** |
| Max observed | 2.02 µs | 4.05 µs | 2.0× |

### Backpressure isolation

| Sink | Caller latency | Proves |
|---|---|---|
| NullSink | 1,136 ns | baseline |
| 10 ms SlowSink | **715 ns** | **Caller NOT blocked by slow sink** |

The SlowSink caller is actually *faster* because the test measures enqueue-only cost;
the drainer handles the 10 ms wait on a background thread, completely invisible to the caller.

### Concurrent throughput — N pre-created threads × 1,000 events each

| Threads | SinkSharp | Serilog | Ratio | Serilog lock contentions |
|---|---|---|---|---|
| 1 | **1.2 ms** | 3.0 ms | **2.5×** | 0 |
| 4 | **3.2 ms** | 31.1 ms | **9.7×** | 1,575 |
| 8 | **9.9 ms** | 47.1 ms | **4.8×** | 2,165 |
| 16 | **11.7 ms** | 57.5 ms | **4.9×** | 549 |

Lock contentions at 4 threads: SinkSharp 1 vs Serilog 1,575. This is the most
practically important difference for concurrent ASP.NET Core applications.

### Producer scaling — N producers × 1,000 logs each

| Producers | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| 1 | **713 µs** | 3,008 µs | **4.2×** |
| 2 | **1,476 µs** | 4,384 µs | **3.0×** |
| 4 | **3,098 µs** | 4,682 µs | **1.5×** |
| 8 | **6,657 µs** | 8,747 µs | **1.3×** |
| 16 | **14.2 ms** | 17.2 ms | **1.2×** |
| 32 | 34.8 ms | 35.2 ms | **~parity** |

At 32 producers on an 8-core machine the stripe count saturates and the advantage
compresses to near-parity. SinkSharp still allocates ~35% less memory at this concurrency.

### Sustained throughput — N-thread burst

| Threads | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| 1 | **853 µs** | 2,886 µs | **3.4×** |
| 8 | **7,660 µs** | 9,487 µs | **1.2×** |
| 32 | 33,906 µs | 35,932 µs | **1.06×** |

### Queue architecture — backpressure decoupling

| Producers | NullSink | 10 ms SlowSink | Result |
|---|---|---|---|
| 1 | 436 µs | 384 µs | SlowSink 12% faster |
| 4 | 1,355 µs | 1,177 µs | SlowSink 13% faster |
| 8 | 3,125 µs | 1,693 µs | SlowSink **46% faster** |
| 16 | 5,898 µs | 3,089 µs | SlowSink **48% faster** |
| 32 | 14,017 µs | 6,519 µs | SlowSink **53% faster** |

SlowSink callers are consistently faster than NullSink callers at 4+ producers because
the parallel drainer stripes absorb the slow sink entirely. Producers never wait for a sink.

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
