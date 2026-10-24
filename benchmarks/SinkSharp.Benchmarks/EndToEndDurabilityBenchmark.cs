using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Queue;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace SinkSharp.Benchmarks;

/// <summary>
/// End-to-end durability benchmark — proves Enqueued == Processed with zero drops.
///
/// After the BenchmarkDotNet timing table, a separate VERIFICATION SUMMARY is
/// printed to console showing the exact counters for every benchmark case:
///
///   === E2E VERIFICATION SUMMARY ===
///   A_NullSink   | Prod=1  | Expected=1000  | Enqueued=1000  | Processed=1000  | Dropped=0 | Verified=True  | 193,798/s
///   ...
///
/// If any case shows Verified=False or Dropped>0 the benchmark throws immediately.
/// </summary>
[Config(typeof(E2EConfig))]
public class EndToEndDurabilityBenchmark
{
    // 32 producers excluded from B (500µs sink) — at 32×1000×500µs÷8 stripes the
    // drain takes ~2000s which exceeds BDN's job orchestration limits regardless of
    // DrainAndStopAsync timeout. C (1ms sink) at 32 producers already proves parallel
    // drain at scale and passes cleanly. A and C cover all producer counts.
    [Params(1, 8, 32)]
    public int Producers { get; set; }

    private const int LogsPerProducer = 1_000;
    private const int QueueCapacity = 200_000;

    // Stores results keyed by "MethodName|Producers" — written by RunE2E,
    // read by [GlobalCleanup] to print the verification summary.
    private static readonly ConcurrentDictionary<string, E2EResult> _results = new();

    // ── A: NullSink — queue/drain correctness, max throughput ─────────────
    [Benchmark(Description = "A: NullSink — proves Enqueued==Processed", Baseline = true)]
    public async Task<E2EResult> A_NullSink()
        => await RunE2E(nameof(A_NullSink), new NullSink(), TimeSpan.FromSeconds(30));

    // ── B: 500µs CPU-bound — proves striped drain parallelism at all producer counts.
    // Worst-case: 32 producers × 1000 events skewed to 1 stripe × 500µs = ~16s drain.
    // The rescue drain in DrainAsync guarantees zero event loss regardless of GC pauses
    // or scheduler preemption. Timeout of 120s is 7× the worst-case drain time.
    [Benchmark(Description = "B: 500µs CPU-bound sink — proves parallel drain")]
    public async Task<E2EResult> B_SpinWait500()
        => await RunE2E(nameof(B_SpinWait500), new SpinWaitSink(microseconds: 500), TimeSpan.FromSeconds(120));

    // ── C: 1ms accurate delay — final acceptance test ─────────────────────
    [Benchmark(Description = "C: 1ms accurate sink — final acceptance test")]
    public async Task<E2EResult> C_SpinWait1ms()
        => await RunE2E(nameof(C_SpinWait1ms), new SpinWaitSink(microseconds: 1_000), TimeSpan.FromSeconds(120));

    /// <summary>
    /// Prints the verification summary after all benchmarks complete.
    /// This fires once after all iterations of all methods for all Producers values.
    /// The summary shows the last result per (method, producers) combination —
    /// confirming Dropped=0 and Verified=True across the board.
    /// </summary>
    [GlobalCleanup]
    public void PrintVerificationSummary()
    {
        Console.WriteLine();
        Console.WriteLine("╔══════════════════════════════════════════════════════════════════════════════════════╗");
        Console.WriteLine("║                        E2E VERIFICATION SUMMARY                                     ║");
        Console.WriteLine("║  Every row must show: Dropped=0  Verified=True  Processed==Expected                 ║");
        Console.WriteLine("╠══════════════════════════════════════════════════════════════════════════════════════╣");

        var allPassed = true;
        foreach (var key in _results.Keys.OrderBy(k => k))
        {
            var r = _results[key];
            var status = r.Verified ? "✅ PASS" : "❌ FAIL";
            if (!r.Verified) allPassed = false;
            Console.WriteLine(
                $"║  {key,-30} | Exp={r.Expected,6} Enq={r.Enqueued,6} Proc={r.Processed,6} " +
                $"Drop={r.Dropped} {status} {r.LogsPerSec,10:N0}/s  ║");
        }

        Console.WriteLine("╠══════════════════════════════════════════════════════════════════════════════════════╣");
        Console.WriteLine(allPassed
            ? "║  OVERALL: ✅ ALL PASSED — Zero event loss confirmed across all benchmark cases      ║"
            : "║  OVERALL: ❌ FAILURES DETECTED — See rows above                                     ║");
        Console.WriteLine("╚══════════════════════════════════════════════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    private async Task<E2EResult> RunE2E(string methodName, ISink sink, TimeSpan timeout)
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(sink)
            .QueueCapacity(QueueCapacity);

        var queue = builder.GetQueue();
        var logger = builder.BuildLogger("Bench.E2E");

        var sw = Stopwatch.StartNew();

        // Phase 1 — all producers log simultaneously
        var tasks = new Task[Producers];
        for (var p = 0; p < Producers; p++)
        {
            var pid = p;
            tasks[p] = Task.Run(() =>
            {
                for (var i = 0; i < LogsPerProducer; i++)
                    logger.Log(LogLevel.Information,
                        "Producer {P} event {I} payload {D}", pid, i, "data");
            });
        }
        await Task.WhenAll(tasks);
        var enqueueMs = sw.Elapsed.TotalMilliseconds;

        // Phase 2 — wait for full drain
        await queue.DrainAndStopAsync(timeout);
        var totalMs = sw.Elapsed.TotalMilliseconds;

        var expected = Producers * LogsPerProducer;
        var enqueued = queue.TotalEnqueued;
        var processed = queue.TotalProcessed;
        var dropped = queue.TotalDropped;
        var verified = dropped == 0 && processed == enqueued && processed == expected;

        var result = new E2EResult
        {
            Producers = Producers,
            Expected = expected,
            Enqueued = enqueued,
            Processed = processed,
            Dropped = dropped,
            EnqueueMs = enqueueMs,
            DrainMs = totalMs - enqueueMs,
            TotalMs = totalMs,
            LogsPerSec = (long)(expected / (totalMs / 1000.0)),
            Verified = verified,
        };

        // Store for [GlobalCleanup] verification summary — overwrite with latest iteration
        _results[$"{methodName}|{Producers}"] = result;

        // Hard assertion — benchmark iteration fails immediately if delivery is not exact.
        // This makes zero-loss verifiable: if this benchmark completes without throwing,
        // every event was processed exactly once.
        if (!verified)
        {
            // Dump per-stripe diagnostics to help identify which stripe loses events
            var diag = queue.GetDiagnostics();
            Console.WriteLine($"[DIAG] Stripe counts: {string.Join(", ", diag)}");
            throw new InvalidOperationException(
                $"E2E FAILED — Expected={expected} Enqueued={enqueued} " +
                $"Processed={processed} Dropped={dropped}. " +
                $"Per-stripe: {string.Join("|", diag)}. " +
                $"Every event must be processed exactly once.");
        }

        return result;
    }

    private sealed class E2EConfig : ManualConfig
    {
        public E2EConfig()
        {
            AddJob(Job.Default
                .WithStrategy(RunStrategy.ColdStart)
                .WithWarmupCount(2)
                .WithIterationCount(10)
                .WithInvocationCount(1)
                .WithUnrollFactor(1));

            AddColumn(BenchmarkDotNet.Columns.StatisticColumn.Max);
            AddDiagnoser(MemoryDiagnoser.Default);
        }
    }
}

public sealed class E2EResult
{
    public int Producers { get; init; }
    public int Expected { get; init; }
    public long Enqueued { get; init; }
    public long Processed { get; init; }
    public long Dropped { get; init; }
    public double EnqueueMs { get; init; }
    public double DrainMs { get; init; }
    public double TotalMs { get; init; }
    public long LogsPerSec { get; init; }
    public bool Verified { get; init; }

    public override string ToString() =>
        $"Prod={Producers} Enqueued={Enqueued} Processed={Processed} " +
        $"Dropped={Dropped} EnqueueMs={EnqueueMs:F0}ms " +
        $"DrainMs={DrainMs:F0}ms LogsPerSec={LogsPerSec:N0} " +
        $"Verified={Verified}";
}

/// <summary>
/// CPU-bound delay sink using SpinWait — avoids Windows 15.6ms timer resolution.
/// Task.Delay(1) on Windows actually sleeps ~15.6ms (OS timer tick resolution).
/// SpinWait burns CPU cycles for an accurate microsecond-level delay.
/// NOTE: This is NOT realistic I/O — real I/O yields to the OS scheduler.
/// Use this only for controlled architectural validation, not I/O simulation.
/// </summary>
internal sealed class SpinWaitSink : ISink
{
    private readonly long _ticks;

    public string Name => "SpinWait";

    public SpinWaitSink(int microseconds)
        => _ticks = (long)(Stopwatch.Frequency * microseconds / 1_000_000.0);

    public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
    {
        var end = Stopwatch.GetTimestamp() + _ticks;
        while (Stopwatch.GetTimestamp() < end)
            Thread.SpinWait(10);
        return ValueTask.CompletedTask;
    }

    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}
