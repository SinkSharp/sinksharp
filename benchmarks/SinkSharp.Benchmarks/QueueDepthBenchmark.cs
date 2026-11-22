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

    // Deliberately smaller than the default (50,000) so SinkDelayMs=5's genuine
    // backpressure (drain rate < enqueue rate, sustained over time) still fills
    // the queue and triggers real drops — that's the scenario this benchmark
    // exists to validate.
    //
    // Must still clear the largest Producers × EventsPerProducer burst
    // (32 × 500 = 16,000) with real headroom at SinkDelayMs=0 (NullSink drains
    // essentially instantly, so that case is documented as "no drop expected").
    // The previous value here (10,000) was below that burst size — on a
    // 16-stripe machine the queue's own per-stripe capacity floor (1,000/stripe,
    // see AsyncLogQueue's constructor) happened to round it up to exactly
    // 16,000, leaving zero headroom and causing spurious drops at Producers=32
    // even with a NullSink, purely from imperfect load distribution across
    // stripes — not the intentional SinkDelayMs=5 backpressure this benchmark
    // is meant to exercise. 2x the largest burst gives real margin regardless
    // of stripe count.
    private const int QueueCapacity = 32_000;

    // ── Observables — read in [IterationCleanup] ───────────────────────────
    //
    // Timing of each counter:
    //   EnqueuedTotal, DroppedTotal, PendingAtProducerCompletion
    //     → snapshotted inside [Benchmark] the moment Task.WaitAll() returns.
    //       The drainer runs concurrently, so PendingAtProducerCompletion can be
    //       less than TotalEnqueued - TotalDropped (drainer already consumed some).
    //
    //   ProcessedTotal, DrainDurationMs
    //     → read AFTER DrainAndStopAsync() in [IterationCleanup].
    //       ProcessedTotal therefore reflects the count after the full shutdown drain.
    //
    // Invariant: ProcessedTotal >= EnqueuedTotal - DroppedTotal
    //   (>= not == because in-flight events at snapshot time are counted by ProcessedTotal
    //    but not yet reflected in PendingAtProducerCompletion)
    //
    // BDN "// Exceptions: N" diagnostic note:
    //   BDN's ThreadingDiagnoser counts ALL thrown exceptions, including caught ones.
    //   DrainAndStopAsync() cancels the internal CTS to stop drainers, which causes
    //   each drainer's ReadAllAsync() to throw OperationCanceledException — caught and
    //   handled correctly inside DrainAsync().  This produces exactly 1 exception per
    //   drainer stripe per iteration in the BDN output.  This is expected and correct,
    //   NOT an error or event loss.
    public long  EnqueuedTotal              { get; private set; }
    public long  ProcessedTotal             { get; private set; }
    public long  DroppedTotal               { get; private set; }
    public int   PendingAtProducerCompletion { get; private set; }  // was QueueDepthAtEnd
    public long  DrainDurationMs            { get; private set; }  // was ShutdownMs

    private SinkSharpLogger   _logger = null!;
    private AsyncLogQueue     _queue  = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        // Pre-warm the process-wide ThreadPool before any iteration runs.
        //
        // Without this, the first few [IterationSetup]/[Benchmark] cycles can
        // start with far fewer worker threads than Producers (32): the pool
        // grows gradually under starvation (roughly one new thread per
        // ~500ms), while this benchmark's burst completes in single-digit
        // milliseconds for SinkDelayMs=0. When that happens, a handful of
        // real OS threads end up running most of the 32 logical Task.Run()
        // producers sequentially — and since each thread is pinned to one
        // stripe for its lifetime (AsyncLogQueue.GetThreadStripe(), by
        // design, to preserve per-thread log ordering), those few threads
        // can overflow their stripes' capacity even though the queue's total
        // capacity has real headroom. That shows up as spurious drops at
        // Producers=32, SinkDelayMs=0 that shrink to zero over the first few
        // iterations purely because the pool happens to warm up as the run
        // progresses — not because anything about the queue changed. This is
        // a benchmark-harness artifact, not a correctness issue (nothing is
        // ever lost or double-counted either way — see the assertions in
        // IterationCleanup), but it makes the "no drop expected" comment on
        // SinkDelayMs=0 iteration-order-dependent instead of reliably true.
        //
        // Ensuring at least as many pool threads as the largest Producers
        // value exist before the first iteration removes that dependency.
        ThreadPool.SetMinThreads(32, 32);
    }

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

        // Snapshot counters the moment all producers finish.
        // The drainer runs concurrently, so PendingAtProducerCompletion is a
        // point-in-time snapshot: it can be less than TotalEnqueued - TotalDropped
        // if the drainer has already consumed some events.  ProcessedTotal is read
        // AFTER the full drain in IterCleanup and will equal or exceed this value.
        PendingAtProducerCompletion = _queue.PendingCount;
        EnqueuedTotal               = _queue.TotalEnqueued;
        DroppedTotal                = _queue.TotalDropped;
    }

    [IterationCleanup]
    public void IterCleanup()
    {
        // Drain everything and time it — proves shutdown doesn't lose events.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _queue.DrainAndStopAsync(TimeSpan.FromSeconds(60))
              .AsTask().GetAwaiter().GetResult();
        sw.Stop();
        DrainDurationMs = sw.ElapsedMilliseconds;
        ProcessedTotal  = _queue.TotalProcessed;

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
        // PendingAtProducerEnd is a point-in-time snapshot (see field docs above).
        Console.WriteLine(
            $"  [QueueDepth] P={Producers} Delay={SinkDelayMs}ms | " +
            $"Enq={EnqueuedTotal} Proc={ProcessedTotal} Drop={DroppedTotal} " +
            $"PendingAtProducerEnd={PendingAtProducerCompletion} DrainMs={DrainDurationMs}");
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
