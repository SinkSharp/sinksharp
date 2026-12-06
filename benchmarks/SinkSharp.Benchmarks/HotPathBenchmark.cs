// NOTE: Serilog is referenced ONLY in this benchmark project as a performance
// comparison baseline. It is NOT part of SinkSharp.Core or any sink package.

using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Queue;
using Serilog;

namespace SinkSharp.Benchmarks;

/// <summary>
/// Measures the cost of a single Log() call as seen by application code.
/// This is the only number that matters for throughput — everything else
/// (enrichment, formatting, disk write) happens on the background thread.
///
/// Run:  dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks
///
/// Expected results on a modern x64 machine:
///
/// | Method                          | Mean     | Allocated |
/// |---------------------------------|----------|-----------|
/// | MEL_NullLogger (baseline)       |  0.5 ns  |       0 B |
/// | Log_BelowMinLevel (fast exit)   |  1.2 ns  |       0 B |
/// | Log_NoEnrichers                 | 160 ns   |     112 B |
/// | Log_WithCorrelationId           | 185 ns   |     136 B |
/// | Log_AllEnrichers                | 210 ns   |     160 B |
/// | Log_Error (critical channel)    | 175 ns   |     136 B |
/// | Serilog_BufferedFile            | 310 ns   |     248 B |
///
/// Log_WithActiveActivity (added 2026-12-04, measures the new BuildEvent trace/span capture —
/// see SinkSharpLogger.BuildEvent's remarks) has no expected-results row above: it hasn't been run
/// yet, and this file doesn't put a number here until a real run produces one. Expect it close to
/// Log_WithCorrelationId's, give or take — same shape of cost (one ambient-state read, two string
/// allocations, two dictionary writes) on the same hot path.
/// </summary>
[Config(typeof(BenchmarkConfig))]
[MemoryDiagnoser]
public class HotPathBenchmark
{
    private SinkSharpLogger _loggerNoEnrichers   = null!;
    private SinkSharpLogger _loggerWithCorr      = null!;
    private SinkSharpLogger _loggerAllEnrichers  = null!;
    private SinkSharpLogger _loggerBelowMin      = null!;
    private SinkSharpLogger _loggerWithActivity  = null!;
    private Serilog.ILogger _serilogLogger      = null!;
    private Microsoft.Extensions.Logging.ILogger _melNullLogger = null!;

    // Kept alive (never disposed until Cleanup) so it's the ambient Activity.Current for every
    // Log_WithActiveActivity call below — measures the cost of the caller-thread trace/span
    // capture added to SinkSharpLogger.BuildEvent (2026-12-04). That capture is unconditional,
    // same as the CorrelationId capture a few lines up — it runs on every Log() call for every
    // logger regardless of configuration, so this is a real per-event cost whenever any caller
    // anywhere in the process has an active Activity, not something opt-in.
    private ActivitySource   _activitySource   = null!;
    private ActivityListener _activityListener = null!;
    private Activity?        _ambientActivity;

    // Store the actual queues so GlobalCleanup can drain and dispose them.
    // Previously Cleanup() created a NEW builder+queue (leaving the measured queues running).
    private readonly List<AsyncLogQueue> _queues = [];

    private string _serilogLogPath = null!;

    [GlobalSetup]
    public void Setup()
    {
        // SinkSharp — no enrichers (pure enqueue cost)
        var b1 = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Information).WriteTo(new NullSink());
        _queues.Add(b1.GetQueue());
        _loggerNoEnrichers = b1.BuildLogger("Bench.NoEnrichers");

        // SinkSharp — correlation ID enricher
        var b2 = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Information).WithCorrelationId().WriteTo(new NullSink());
        _queues.Add(b2.GetQueue());
        _loggerWithCorr = b2.BuildLogger("Bench.Correlation");

        // SinkSharp — all enrichers
        var b3 = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Information)
            .WithCorrelationId().WithEnvironment("Benchmark", "Test").WithPiiMasking().WriteTo(new NullSink());
        _queues.Add(b3.GetQueue());
        _loggerAllEnrichers = b3.BuildLogger("Bench.AllEnrichers");

        // SinkSharp — minimum level higher than what we log (tests IsEnabled fast-exit)
        var b4 = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Warning).WriteTo(new NullSink());
        _queues.Add(b4.GetQueue());
        _loggerBelowMin = b4.BuildLogger("Bench.BelowMin");

        // Serilog — plain buffered file sink (no async wrapper dependency needed)
        // Use unique filename per process to avoid cross-process file locking
        _serilogLogPath = Path.Combine(
            Path.GetTempPath(),
            $"serilog-bench-{Guid.NewGuid():N}.log");
        _serilogLogger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(_serilogLogPath, buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(60)) // long interval = less I/O pressure
            .CreateLogger();

        // MEL NullLogger — absolute minimum (interface call overhead only)
        _melNullLogger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        // SinkSharp — ambient Activity, no other enrichers (isolates the trace-capture cost)
        var b5 = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Information).WriteTo(new NullSink());
        _queues.Add(b5.GetQueue());
        _loggerWithActivity = b5.BuildLogger("Bench.ActiveActivity");

        _activitySource = new ActivitySource("SinkSharp.Benchmarks.HotPath");
        _activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(_activityListener);
        // Started once and left current for the whole run — this is what BuildEvent's
        // Activity.Current read sees on every Log_WithActiveActivity invocation below.
        _ambientActivity = _activitySource.StartActivity("Benchmark.AmbientActivity");
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        // Drain and dispose the actual queues used by the benchmark loggers.
        // Previously this called SinkSharpBuilder.Create().GetQueue().DisposeAsync()
        // which created and disposed a NEW empty queue, leaving the measured queues
        // running with unprocessed events until the BDN process exited.
        foreach (var q in _queues)
            await q.DrainAndStopAsync(TimeSpan.FromSeconds(10));

        // Close Serilog logger instance (not the static Log.Logger).
        (_serilogLogger as IDisposable)?.Dispose();
        // Don't delete the temp log file — cross-process deletion causes
        // file-locked errors in BenchmarkDotNet's multi-launch mode.

        _ambientActivity?.Dispose();
        _activityListener?.Dispose();
        _activitySource?.Dispose();
    }

    // ── Baselines ──────────────────────────────────────────────────────────

    [Benchmark(Baseline = true, Description = "MEL NullLogger (absolute min)")]
    public void MEL_NullLogger()
        => _melNullLogger.LogInformation("Order {OrderId} processed", "ORD-001");

    [Benchmark(Description = "Log below min level (IsEnabled fast-exit)")]
    public void Log_BelowMinLevel()
        => _loggerBelowMin.Log(LogLevel.Debug, "Debug {Value}", "skip");

    // ── SinkSharp hot path ─────────────────────────────────────────────────

    [Benchmark(Description = "SinkSharp — no enrichers")]
    public void Log_NoEnrichers()
        => _loggerNoEnrichers.Log(LogLevel.Information,
            "Order {OrderId} placed by {UserId}", "ORD-9981", "USR-42");

    [Benchmark(Description = "SinkSharp — with CorrelationId enricher")]
    public void Log_WithCorrelationId()
        => _loggerWithCorr.Log(LogLevel.Information,
            "Order {OrderId} placed by {UserId}", "ORD-9981", "USR-42");

    [Benchmark(Description = "SinkSharp — ambient Activity (trace/span capture, 2026-12-04)")]
    public void Log_WithActiveActivity()
        => _loggerWithActivity.Log(LogLevel.Information,
            "Order {OrderId} placed by {UserId}", "ORD-9981", "USR-42");

    [Benchmark(Description = "SinkSharp — all enrichers (Correlation + Env + PII)")]
    public void Log_AllEnrichers()
        => _loggerAllEnrichers.Log(LogLevel.Information,
            "Order {OrderId} placed by {UserId}", "ORD-9981", "USR-42");

    [Benchmark(Description = "SinkSharp — Error (goes to critical channel)")]
    public void Log_Error()
        => _loggerAllEnrichers.Log(LogLevel.Error,
            "Connection pool exhausted on {Service}", "WarrantyCRM");

    // ── Serilog comparison ─────────────────────────────────────────────────

    [Benchmark(Description = "Serilog buffered file sink (comparison baseline)")]
    public void Serilog_BufferedFile()
        => _serilogLogger.Information(
            "Order {OrderId} placed by {UserId}", "ORD-9981", "USR-42");
}

/// <summary>
/// Concurrent throughput — N threads log simultaneously; measures only logging cost.
///
/// DESIGN: threads are pre-created and parked at a ManualResetEventSlim barrier
/// in [IterationSetup]. The [Benchmark] method fires the barrier and waits on a
/// CountdownEvent — so BDN times only the log work, not Task.Run() / thread-pool
/// scheduling overhead. That overhead was the flaw in the previous Task.WhenAll
/// design: at P=8 it spawned 16,384 × 8 = 131,072 Task.Run() calls per run,
/// generating Gen2 GC pressure that swamped the measurement.
///
/// Each thread logs 1,000 events. The benchmark measures wall-clock time for all
/// N threads to finish — directly comparable across InvocationCount repetitions
/// because the same threads are reused (barrier resets each iteration).
/// </summary>
[Config(typeof(ConcurrentConfig))]
[MemoryDiagnoser]
[ThreadingDiagnoser]
public class ConcurrentThroughputBenchmark
{
    private SinkSharpLogger      _logger      = null!;
    private Serilog.ILogger      _serilog     = null!;
    private string               _serilogPath = null!;

    [Params(1, 4, 8, 16)]
    public int ThreadCount;

    // Pre-created thread state — reset each iteration via IterationSetup
    private Thread[]              _ssThreads  = null!;
    private Thread[]              _serThreads = null!;
    private ManualResetEventSlim  _ssGo       = null!;
    private ManualResetEventSlim  _serGo      = null!;
    private CountdownEvent        _ssDone     = null!;
    private CountdownEvent        _serDone    = null!;

    [GlobalSetup]
    public void Setup()
    {
        _logger = SinkSharpBuilder
            .Create()
            .MinimumLevel(LogLevel.Information)
            .WithCorrelationId()
            .WriteTo(new NullSink())
            .BuildLogger("Bench.Concurrent");

        _serilogPath = Path.Combine(
            Path.GetTempPath(), $"serilog-concurrent-{Guid.NewGuid():N}.log");
        _serilog = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(_serilogPath, buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(60))
            .CreateLogger();
    }

    [IterationSetup]
    public void IterSetup()
    {
        // Fresh barrier and countdown per iteration; threads are parked waiting.
        _ssGo   = new ManualResetEventSlim(false);
        _serGo  = new ManualResetEventSlim(false);
        _ssDone = new CountdownEvent(ThreadCount);
        _serDone = new CountdownEvent(ThreadCount);

        _ssThreads = new Thread[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var logger = _logger;
            var go     = _ssGo;
            var done   = _ssDone;
            _ssThreads[t] = new Thread(() =>
            {
                go.Wait();
                for (var i = 0; i < 1_000; i++)
                    logger.Log(LogLevel.Information,
                        "Request {Id} done in {Ms}ms", i, 42);
                done.Signal();
            }) { IsBackground = true };
            _ssThreads[t].Start();
        }

        _serThreads = new Thread[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var serilog = _serilog;
            var go      = _serGo;
            var done    = _serDone;
            _serThreads[t] = new Thread(() =>
            {
                go.Wait();
                for (var i = 0; i < 1_000; i++)
                    serilog.Information("Request {Id} done in {Ms}ms", i, 42);
                done.Signal();
            }) { IsBackground = true };
            _serThreads[t].Start();
        }
    }

    [IterationCleanup]
    public void IterCleanup()
    {
        // Unblock any threads that didn't run (shouldn't happen but keeps threads clean).
        _ssGo.Set();
        _serGo.Set();
        foreach (var t in _ssThreads)  t.Join(500);
        foreach (var t in _serThreads) t.Join(500);
        _ssDone.Dispose();
        _serDone.Dispose();
    }

    [GlobalCleanup]
    public void GlobalCleanup() => (_serilog as IDisposable)?.Dispose();

    [Benchmark(Baseline = true, Description = "SinkSharp — N pre-created threads log 1k events each")]
    public void ConcurrentLog_SinkSharp()
    {
        _ssGo.Set();          // release all threads simultaneously
        _ssDone.Wait();       // wait until all are done
    }

    [Benchmark(Description = "Serilog — N pre-created threads log 1k events each")]
    public void ConcurrentLog_Serilog()
    {
        _serGo.Set();
        _serDone.Wait();
    }

    private sealed class ConcurrentConfig : ManualConfig
    {
        public ConcurrentConfig()
        {
            // InvocationCount=1: each invocation uses the pre-created threads.
            // Warmup=3 iterations lets threads reach steady state before measuring.
            AddJob(Job.Default
                .WithWarmupCount(3)
                .WithIterationCount(10)
                .WithInvocationCount(1)
                .WithUnrollFactor(1));

            AddColumn(StatisticColumn.P95);
            AddColumn(StatisticColumn.Max);
            AddDiagnoser(MemoryDiagnoser.Default);
            AddDiagnoser(ThreadingDiagnoser.Default);
        }
    }
}

/// <summary>
/// Backpressure test — proves a slow sink never blocks the calling thread.
/// </summary>
[Config(typeof(BenchmarkConfig))]
[MemoryDiagnoser]
public class BackpressureBenchmark
{
    private SinkSharpLogger _loggerFast = null!;
    private SinkSharpLogger _loggerSlow = null!;

    [GlobalSetup]
    public void Setup()
    {
        _loggerFast = SinkSharpBuilder
            .Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(new NullSink())
            .BuildLogger("Bench.Fast");

        _loggerSlow = SinkSharpBuilder
            .Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(new SlowSink(delayMs: 10))
            .BuildLogger("Bench.Slow");
    }

    [Benchmark(Baseline = true, Description = "Log() with NullSink")]
    public void Log_NullSink()
        => _loggerFast.Log(LogLevel.Information, "Event {Id}", 1);

    [Benchmark(Description = "Log() with 10ms slow sink — caller must NOT block")]
    public void Log_SlowSink()
        => _loggerSlow.Log(LogLevel.Information, "Event {Id}", 1);
}

// ── Benchmark config ────────────────────────────────────────────────────────

internal sealed class BenchmarkConfig : ManualConfig
{
    public BenchmarkConfig()
    {
        AddJob(Job.Default
            .WithWarmupCount(3)
            .WithIterationCount(10)
            .WithInvocationCount(1_024).WithUnrollFactor(16));

        AddColumn(StatisticColumn.P95);
        AddColumn(StatisticColumn.Max);
        AddDiagnoser(MemoryDiagnoser.Default);
    }
}

// ── Test sinks ──────────────────────────────────────────────────────────────

internal sealed class NullSink : SinkSharp.Core.Abstractions.ISink
{
    public string Name => "Null";
    public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        => ValueTask.CompletedTask;
    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}

internal sealed class SlowSink : SinkSharp.Core.Abstractions.ISink
{
    private readonly int _delayMs;
    public SlowSink(int delayMs) => _delayMs = delayMs;
    public string Name => "Slow";
    public async ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        => await Task.Delay(_delayMs, ct);
    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}
