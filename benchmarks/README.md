# SinkSharp Benchmarks

All benchmarks run with BenchmarkDotNet v0.14.0, .NET 9.0.20, Windows 11 X64 RyuJIT AVX2.
Final numbers from a clean run with antivirus disabled and no competing processes.

## Run benchmarks

```bash
cd benchmarks/SinkSharp.Benchmarks
dotnet run -c Release
```

> **Tip for clean results:** Disable antivirus temporarily and close all other apps
> before running. High StdDev (>10%) indicates a noisy environment.

---

## Results — v1.0.2 final clean run

### Hot path latency (single caller thread)

| Benchmark | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| No enrichers | **435 ns** | 1,742 ns | **4.0× faster** |
| CorrelationId enricher | **453 ns** | 1,742 ns | **3.8× faster** |
| All enrichers (Correlation + Env + PII) | **473 ns** | 1,742 ns | **3.7× faster** |
| Error → critical channel | **530 ns** | 1,742 ns | **3.3× faster** |
| IsEnabled fast-exit (below min level) | **2.5 ns** | — | — |

### Allocation per log call

| Props | SinkSharp | Serilog | Result |
|---|---|---|---|
| 0 (no template placeholders) | 209 B | 161 B | — (enrichers included) |
| 1 property | 377 B | 361 B | — (known 4% gap) |
| 3 properties | **412 B** | 473 B | **13% less** |

### P99 latency — mixed load (80% Info / 15% Warn / 5% Error)

| | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| P99 mixed load | **444 ns** | 2,009 ns | **4.5× faster** |
| Max spike | 516 ns | 2,845 ns | 5.5× less |

### Producer scaling — N producers × 1,000 logs each

| Producers | SinkSharp | Serilog | Ratio | Serilog lock contentions |
|---|---|---|---|---|
| 1 | **456 μs** | 2,515 μs | **5.5×** | 0 |
| 2 | **635 μs** | 4,199 μs | **6.6×** | 5 |
| 4 | 1,301 μs | 5,808 μs | **4.5×** | 25 |
| 8 | 3,480 μs | 4,745 μs | **1.4×** | 34 |
| 16 | 7,240 μs | 9,128 μs | **1.3×** | 253 |
| 32 | 26,835 μs | 29,147 μs | 1.1× | **207 vs 0** |

### Sustained throughput — N-thread burst

| Threads | SinkSharp | Serilog | Ratio |
|---|---|---|---|
| 1 | **464 μs** | 2,274 μs | **4.9×** |
| 8 | **2,522 μs** | 4,371 μs | **1.7×** |
| 32 | 23,602 μs | 26,034 μs | 1.1× |

### Lock contention at 32 producers

| | SinkSharp | Serilog |
|---|---|---|
| Lock contentions | **0** | **207** |

### Backpressure isolation

| Sink | Caller latency | Proves |
|---|---|---|
| NullSink | 430 ns | baseline |
| 10ms SlowSink | 458 ns | **Caller NOT blocked by slow sink** |

### End-to-end durability

| Producers | Result |
|---|---|
| 1 | ✅ Enqueued == Processed, zero dropped |
| 8 | ✅ Enqueued == Processed, zero dropped |
| 32 | ✅ Enqueued == Processed, zero dropped |

---

## Benchmark descriptions

| File | What it measures |
|---|---|
| `HotPathBenchmark` | Caller-thread cost — enqueue + template render + enrichers |
| `AllocationEliminationBenchmark` | GC pressure per log call (0/1/3 properties) |
| `P99LatencyBenchmark` | Tail latency under realistic mixed-level load |
| `ProducerScalingBenchmark` | Throughput as producer count scales 1→32 |
| `SustainedThroughputBenchmark` | Sustained N-thread burst throughput |
| `QueueArchitectureBenchmark` | Striped queue isolation — NullSink vs 10ms SlowSink |
| `BackpressureBenchmark` | Proves caller is never blocked by a slow sink |
| `EndToEndDurabilityBenchmark` | Proves Enqueued == Processed (zero dropped events) |
| `ConcurrentThroughputBenchmark` | Raw throughput at 1/4/8/16 concurrent threads |
