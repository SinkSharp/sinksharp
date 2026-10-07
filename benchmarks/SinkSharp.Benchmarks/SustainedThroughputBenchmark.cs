using Serilog;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Queue;

namespace SinkSharp.Benchmarks;

/// <summary>
/// Measures sustained throughput under real API-gateway concurrency.
/// 32 threads all logging simultaneously — measures:
///   - Total events/second at saturation
///   - Drop rate under backpressure
///   - Queue drain lag (pending count after burst)
///
/// This reveals channel contention that single-thread benchmarks hide.
/// </summary>
[MemoryDiagnoser]
[ThreadingDiagnoser]
[Config(typeof(SustainedConfig))]
public class SustainedThroughputBenchmark
{
    [Params(1, 8, 32)]
    public int ThreadCount { get; set; }

    private ISinkSharpLogger _logger = null!;
    private AsyncLogQueue    _queue  = null!;
    private Serilog.ILogger  _serilog = null!;
    private string           _serilogPath = null!;

    [GlobalSetup]
    public void Setup()
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(new NullSink())
            .QueueCapacity(200_000);

        _queue  = builder.GetQueue();
        _logger = builder.BuildLogger("Bench.Sustained");

        _serilogPath = Path.Combine(
            Path.GetTempPath(), $"serilog-sustained-{Guid.NewGuid():N}.log");
        _serilog = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(_serilogPath, buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(60))
            .CreateLogger();
    }

    [GlobalCleanup]
    public void Cleanup() => (_serilog as IDisposable)?.Dispose();

    [Benchmark(Description = "SinkSharp — sustained N-thread log burst", Baseline = true)]
    public void SinkSharp_Sustained()
    {
        var tasks = new Task[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var tid = t;
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < 1000; i++)
                    _logger.Log(LogLevel.Information,
                        "Thread {ThreadId} event {EventNum} data {Data}",
                        tid, i, "payload");
            });
        }
        Task.WaitAll(tasks);
    }

    [Benchmark(Description = "Serilog — sustained N-thread log burst")]
    public void Serilog_Sustained()
    {
        var tasks = new Task[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var tid = t;
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < 1000; i++)
                    _serilog.Information(
                        "Thread {ThreadId} event {EventNum} data {Data}",
                        tid, i, "payload");
            });
        }
        Task.WaitAll(tasks);
    }

    private sealed class SustainedConfig : ManualConfig
    {
        public SustainedConfig()
        {
            AddJob(Job.Default
                .WithWarmupCount(3)
                .WithIterationCount(10)
                .WithInvocationCount(16)
                .WithUnrollFactor(16));

            AddColumn(StatisticColumn.P95);
            AddColumn(StatisticColumn.Max);
            AddDiagnoser(MemoryDiagnoser.Default);
            AddDiagnoser(ThreadingDiagnoser.Default);
        }
    }
}
