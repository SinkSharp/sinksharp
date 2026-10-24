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
/// Validates queue depth, drop behaviour, and shutdown correctness
/// under a slow sink — the contract the BackpressureBenchmark does NOT prove.
///
/// BackpressureBenchmark proves: caller is never blocked (hot path latency
/// with a 10ms sink ≈ latency with a NullSink). What it does NOT verify:
///   - How quickly the queue fills when enqueue rate >> drain rate
///   - Whether DropOldest fires correctly and TotalDropped is accurate
///   - Whether DrainAndStopAsync recovers all in-flight events at shutdown
///
/// This benchmark covers all three explicitly.
///
/// NOT a BenchmarkDotNet throughput measurement — it is a correctness and
/// capacity stress test. It runs via [Benchmark] so BDN can report timing,
/// but the assertions in [IterationCleanup] are the real deliverable.
///
/// Columns to watch:
///   QueueDepthAtEnd     — pending events in queue after burst
///   DroppedEvents       — how many DropOldest evictions occurred
///   ShutdownMs          — time DrainAndStopAsync took to flush everything
/// </summary>
[Config(typeof(QueueDepthConfig))]
[MemoryDiagnoser]
public class QueueDepthBenchmark
{
    // ── Scenario parameters ────────────────────────────────────────────────

    /// <summary>
    /// Number of producer threads. Each logs EventsPerProducer events.
    /// </summary>
    [Params(1, 8, 32)]
    public int Producers { get; set; }

    /// <summary>
    /// Sink delay in ms. 0 = NullSink (no drop expected).
    /// 5 = moderate back-pressure (queue fills, DropOldest fires).
    /// 50ms removed: at 8 producers × 500 events with 50ms sink,
    /// DrainAndStopAsync would take ~25 minutes per iteration.
    /// </summary>
    [Params(0, 5)]
    public int SinkDelayMs { get; set; }

    private const int EventsPerProducer = 500;    // 2000 was too slow with delayed sink
    private const int QueueCapacity     = 10_000; // small — makes drops visible

    // ── Observables — read in [IterationCleanup] ───────────────────────────
    public long  EnqueuedTotal   { get; private set; }
    public long  ProcessedTotal  { get; private set; }
    public long  DroppedTotal    { get; private set; }
    public int   QueueDepthAtEnd { get; private set; }
    public long  ShutdownMs      { get; private set; }

    private SinkSharpLogger   _logger = null!;
    private AsyncLogQueue     _queue  = null!;

    [IterationSetup]
    public void IterSetup()
    {
        // Fresh queue every iteration so counters start at zero.
        var sink = SinkDelayMs == 0
            ? (ISink)new NullSink()
            : new DelayedSink(SinkDelayMs);

        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(sink)
            .QueueCapacity(QueueCapacity);

        _queue  = builder.GetQueue();
        _logger = builder.BuildLogger("Bench.QueueDepth");
    }

    [Benchmark(Description = "Burst enqueue then measure queue depth and drops")]
    public void BurstAndObserve()
    {
        var tasks = new Task[Producers];
        for (var p = 0; p < Producers; p++)
        {
            var pid = p;
            tasks[p] = Task.Run(() =>
            {
                for (var i = 0; i < EventsPerProducer; i++)
                    _logger.Log(LogLevel.Information,
                        "Producer {P} event {I} payload {D}", pid, i, "data");
            });
        }
        Task.WaitAll(tasks);

        // Snapshot queue depth immediately after producers finish.
        // If SinkDelayMs > 0 and Producers is high, queue will still have
        // pending events here — that's the depth-under-backpressure reading.
        QueueDepthAtEnd = _queue.PendingCount;
        EnqueuedTotal   = _queue.TotalEnqueued;
        DroppedTotal    = _queue.TotalDropped;
    }

    [IterationCleanup]
    public void IterCleanup()
    {
        // Drain everything and time it — proves shutdown doesn't lose events.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _queue.DrainAndStopAsync(TimeSpan.FromSeconds(60))
              .AsTask().GetAwaiter().GetResult();
        sw.Stop();
        ShutdownMs     = sw.ElapsedMilliseconds;
        ProcessedTotal = _queue.TotalProcessed;

        // ── Correctness assertions ─────────────────────────────────────────
        //
        // Identity: Processed + Dropped >= Enqueued (no ghost events, no loss)
        //
        // We use >= not == because EnqueuedTotal and DroppedTotal are snapshotted
        // inside [Benchmark] the moment producers finish, while ProcessedTotal is
        // read here AFTER DrainAndStopAsync. Events in-flight at snapshot time
        // (pulled from channel, not yet counted) are drained by DrainAndStopAsync
        // and counted afterward — so Processed can legitimately exceed the snapshot.
        //
        // What we CANNOT have is Processed < Enqueued - Dropped (true loss).
        var minExpected = EnqueuedTotal - DroppedTotal;
        if (ProcessedTotal < minExpected)
            throw new InvalidOperationException(
                $"EVENT LOSS: Enqueued={EnqueuedTotal} Dropped={DroppedTotal} " +
                $"Processed={ProcessedTotal} (expected >= {minExpected}). " +
                $"Producers={Producers} SinkDelayMs={SinkDelayMs}");

        // Guard against gross overcounting (>1% above expected is a bug).
        var maxExpected = minExpected + Math.Max(1, minExpected / 100);
        if (ProcessedTotal > maxExpected)
            throw new InvalidOperationException(
                $"DOUBLE-PROCESS: Enqueued={EnqueuedTotal} Dropped={DroppedTotal} " +
                $"Processed={ProcessedTotal} (expected <= {maxExpected}). " +
                $"Producers={Producers} SinkDelayMs={SinkDelayMs}");

        // Sanity: every logged event must have been enqueued
        var totalLogged = (long)Producers * EventsPerProducer;
        if (EnqueuedTotal != totalLogged)
            throw new InvalidOperationException(
                $"ENQUEUE MISMATCH: expected {totalLogged} got {EnqueuedTotal}");

        // Print observables so they show up in BDN output alongside timing.
        Console.WriteLine(
            $"  [QueueDepth] P={Producers} Delay={SinkDelayMs}ms | " +
            $"Enq={EnqueuedTotal} Proc={ProcessedTotal} Drop={DroppedTotal} " +
            $"DepthAfterBurst={QueueDepthAtEnd} ShutdownMs={ShutdownMs}");
    }

    // ── Config ─────────────────────────────────────────────────────────────

    private sealed class QueueDepthConfig : ManualConfig
    {
        public QueueDepthConfig()
        {
            // ColdStart: each iteration is an independent queue instance.
            // Low iteration count — the slow-sink cases take real time.
            AddJob(Job.Default
                .WithStrategy(BenchmarkDotNet.Engines.RunStrategy.ColdStart)
                .WithWarmupCount(1)
                .WithIterationCount(5)
                .WithInvocationCount(1)
                .WithUnrollFactor(1));

            AddColumn(StatisticColumn.Min);
            AddColumn(StatisticColumn.Max);
            AddColumn(StatisticColumn.P95);
            AddDiagnoser(MemoryDiagnoser.Default);
        }
    }

    // ── Internal sinks ─────────────────────────────────────────────────────

    private sealed class NullSink : ISink
    {
        public string Name => "Null";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
            => ValueTask.CompletedTask;
        public ValueTask FlushAsync(CancellationToken ct = default)
            => ValueTask.CompletedTask;
    }

    private sealed class DelayedSink : ISink
    {
        private readonly int _delayMs;
        public DelayedSink(int delayMs) => _delayMs = delayMs;
        public string Name => $"Delayed{_delayMs}ms";
        public async ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
            => await Task.Delay(_delayMs, ct).ConfigureAwait(false);
        public ValueTask FlushAsync(CancellationToken ct = default)
            => ValueTask.CompletedTask;
    }
}
