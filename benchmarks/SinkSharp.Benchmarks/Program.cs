using BenchmarkDotNet.Running;
using SinkSharp.Benchmarks;

// ─────────────────────────────────────────────────────────────────────────────
// SinkSharp Performance Benchmarks
//
// Run all:
//   dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks
//
// Run one group:
//   dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks -- --filter *HotPath*
//   dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks -- --filter *Concurrent*
//   dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks -- --filter *Backpressure*
//   dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks -- --filter *AsyncWrapper*
//   dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks -- --filter *KafkaSink*
//
// Output goes to: BenchmarkDotNet.Artifacts/results/
// ─────────────────────────────────────────────────────────────────────────────

BenchmarkSwitcher.FromAssembly(typeof(HotPathBenchmark).Assembly).Run(args);
