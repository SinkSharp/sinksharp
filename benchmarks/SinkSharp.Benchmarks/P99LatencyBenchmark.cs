using Serilog;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Benchmarks;

/// <summary>
/// Measures P99 latency — what enterprise SLAs are built on.
/// Simulates realistic API-gateway load:
///   80% Info  (happy path logging)
///   15% Warn  (slow requests, retries)
///    5% Error (failures → critical channel, never dropped)
///
/// Run with more iterations than normal to capture GC pause spikes.
/// The P95/Max columns show worst-case caller impact.
/// </summary>
[MemoryDiagnoser]
[ThreadingDiagnoser]
[Config(typeof(P99Config))]
public class P99LatencyBenchmark
{
    private ISinkSharpLogger _logger = null!;
    private Serilog.ILogger  _serilog = null!;
    private string           _serilogPath = null!;
    private int              _callCount;

    [GlobalSetup]
    public void Setup()
    {
        _logger = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WithCorrelationId()
            .WriteTo(new NullSink())
            .BuildLogger("Bench.P99");

        _serilogPath = Path.Combine(
            Path.GetTempPath(), $"serilog-p99-{Guid.NewGuid():N}.log");
        _serilog = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(_serilogPath, buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(60))
            .CreateLogger();
    }

    [GlobalCleanup]
    public void Cleanup() => (_serilog as IDisposable)?.Dispose();

    [Benchmark(Description = "SinkSharp — mixed load (80% Info / 15% Warn / 5% Error)", Baseline = true)]
    public void SinkSharp_MixedLoad()
    {
        var n = Interlocked.Increment(ref _callCount) % 20;
        if (n < 16)
            _logger.Log(LogLevel.Information, "Request {RequestId} handled in {Ms}ms", n, 42);
        else if (n < 19)
            _logger.Log(LogLevel.Warning, "Slow request {RequestId} took {Ms}ms", n, 850);
        else
            _logger.Log(LogLevel.Error, "Request {RequestId} failed with {Status}", n, 500);
    }

    [Benchmark(Description = "Serilog — mixed load (80% Info / 15% Warn / 5% Error)")]
    public void Serilog_MixedLoad()
    {
        var n = Interlocked.Increment(ref _callCount) % 20;
        if (n < 16)
            _serilog.Information("Request {RequestId} handled in {Ms}ms", n, 42);
        else if (n < 19)
            _serilog.Warning("Slow request {RequestId} took {Ms}ms", n, 850);
        else
            _serilog.Error("Request {RequestId} failed with {Status}", n, 500);
    }

    private sealed class P99Config : ManualConfig
    {
        public P99Config()
        {
            // More iterations to capture GC pause spikes in P99
            AddJob(Job.Default
                .WithWarmupCount(5)
                .WithIterationCount(30)
                .WithInvocationCount(4096)
                .WithUnrollFactor(16));

            AddColumn(StatisticColumn.P95);
            AddColumn(StatisticColumn.Max);
            AddDiagnoser(MemoryDiagnoser.Default);
            AddDiagnoser(ThreadingDiagnoser.Default);
        }
    }
}
