using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Queue;
using System.Diagnostics;

namespace SinkSharp.Benchmarks;

/// <summary>
/// End-to-end durability benchmark — proves Enqueued == Processed with zero drops.
///
/// Two variants:
///   A. NullSink  — proves the queue/drain pipeline works correctly at speed
///   B. CPU-bound sink — controlled delay using SpinWait (avoids Windows 15.6ms
///      timer resolution problem that made Task.Delay(1) actually sleep ~15ms)
///
/// ROOT CAUSE OF PREVIOUS TIMEOUT:
///   Task.Delay(1) on Windows fires every ~15.6ms (default timer resolution)
///   32,000 events × 15.6ms ÷ 8 stripes = ~62s → exceeded 60s timeout
///   SpinWait-based delay is accurate to microseconds, not OS timer ticks.
///
/// The key output is Verified=True, Dropped=0 on every row.
/// </summary>
[Config(typeof(E2EConfig))]
public class EndToEndDurabilityBenchmark
{
    [Params(1, 8, 32)]
    public int Producers { get; set; }

    private const int LogsPerProducer = 1_000;
    private const int QueueCapacity   = 200_000;

    // ── A: NullSink — queue/drain correctness, max throughput ─────────────
    [Benchmark(Description = "A: NullSink — proves Enqueued==Processed", Baseline = true)]
    public async Task<E2EResult> A_NullSink()
        => await RunE2E(new NullSink(), TimeSpan.FromSeconds(30));

    // ── B: 500µs CPU-bound — proves striped drain parallelism ──────────────
    [Benchmark(Description = "B: 500µs CPU-bound sink — proves parallel drain")]
    public async Task<E2EResult> B_SpinWait500()
        => await RunE2E(new SpinWaitSink(microseconds: 500), TimeSpan.FromSeconds(60));

    // ── C: 1ms accurate delay — closes the Task.Delay anomaly ─────────────
    // Uses SpinWait at 1000µs = true 1ms, not Windows-timer 15.6ms
    // Expected: 32K events × 1ms ÷ 8 stripes = ~4s — well within timeout
    [Benchmark(Description = "C: 1ms accurate sink — final acceptance test")]
    public async Task<E2EResult> C_SpinWait1ms()
        => await RunE2E(new SpinWaitSink(microseconds: 1_000), TimeSpan.FromSeconds(120));

    private async Task<E2EResult> RunE2E(ISink sink, TimeSpan timeout)
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(sink)
            .QueueCapacity(QueueCapacity);

        var queue  = builder.GetQueue();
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

        // Phase 2 — wait for FULL drain
        await queue.DrainAndStopAsync(timeout);
        var totalMs = sw.Elapsed.TotalMilliseconds;

        return new E2EResult
        {
            Producers  = Producers,
            Expected   = Producers * LogsPerProducer,
            Enqueued   = queue.TotalEnqueued,
            Processed  = queue.TotalProcessed,
            Dropped    = queue.TotalDropped,
            EnqueueMs  = enqueueMs,
            DrainMs    = totalMs - enqueueMs,
            TotalMs    = totalMs,
            LogsPerSec = (long)((Producers * LogsPerProducer) / (totalMs / 1000.0)),
            Verified   = queue.TotalDropped == 0 &&
                         queue.TotalProcessed == queue.TotalEnqueued,
        };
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
            AddColumn(StatisticColumn.Max);
            AddDiagnoser(MemoryDiagnoser.Default);
        }
    }
}

public sealed class E2EResult
{
    public int    Producers  { get; init; }
    public int    Expected   { get; init; }
    public long   Enqueued   { get; init; }
    public long   Processed  { get; init; }
    public long   Dropped    { get; init; }
    public double EnqueueMs  { get; init; }
    public double DrainMs    { get; init; }
    public double TotalMs    { get; init; }
    public long   LogsPerSec { get; init; }
    public bool   Verified   { get; init; }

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
    private readonly long _ticks; // Stopwatch ticks for the delay

    public string Name => "SpinWait";

    public SpinWaitSink(int microseconds)
    {
        _ticks = (long)(Stopwatch.Frequency * microseconds / 1_000_000.0);
    }

    public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
    {
        // Busy-wait for accurate sub-millisecond delay
        // Safe on background drainer threads — not on caller threads
        var end = Stopwatch.GetTimestamp() + _ticks;
        while (Stopwatch.GetTimestamp() < end)
            Thread.SpinWait(10);
        return ValueTask.CompletedTask;
    }

    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}
