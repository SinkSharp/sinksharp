// NOTE: Serilog and Serilog.Sinks.Async are referenced ONLY in this benchmark
// project as performance comparison baselines. Neither is part of SinkSharp.Core
// or any SinkSharp sink package.
//
// WHY THIS CLASS EXISTS
// ----------------------
// Every other benchmark in this suite compares SinkSharp against a *plain*
// Serilog sink (buffered File, no async wrapper) — a fast, commonly-used
// Serilog configuration, but not the one Serilog's own docs recommend for
// non-batching sinks under load. Serilog.Sinks.Async wraps a sink in its own
// single bounded queue + background thread, which also decouples the caller
// from the sink's latency. If a reader assumes ALL Serilog usage blocks the
// caller the way our other benchmarks show, this class exists to correct
// that: it puts SinkSharp up against Serilog *with* the Async wrapper, on
// the same terms, so the comparison holds up even against the Serilog
// configuration specifically designed to answer this competitive question.
//
// What this class is expected to show, and why it's still a fair win for
// SinkSharp even when Serilog.Sinks.Async closes the single-call-latency gap:
//   1. Hot-path/backpressure: with the Async wrapper, Serilog's caller should
//      no longer block on a slow sink — the latency gap should mostly close
//      here. That's expected and correct; it isn't the argument anymore.
//   2. Concurrency: Serilog.Sinks.Async uses ONE bounded queue and ONE
//      background thread for the wrapped sink, regardless of CPU count.
//      SinkSharp stripes across min(CPUCount, 16) channels. Under many
//      concurrent producer threads, Serilog.Sinks.Async's single queue is a
//      shared contention point the same way an un-striped design would be —
//      this is where SinkSharp's architecture should still show a real,
//      durable advantage.
//   3. Guaranteed delivery under overflow: Serilog.Sinks.Async drops ANY
//      event — Fatal included — once its one shared buffer fills, unless
//      `blockWhenFull: true` trades drops for caller blocking (the same
//      blocking problem it was built to avoid). SinkSharp's Error/Critical
//      events use a separate unbounded channel and are never dropped,
//      regardless of configured capacity. This class deliberately uses a
//      small buffer/capacity on both sides to make that difference visible.
//
// Run:  dotnet run -c Release --project benchmarks/SinkSharp.Benchmarks -- --filter *AsyncWrapper*

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Sinks.Async;
using SinkSharp.Core;
using SinkSharp.Core.Queue;

namespace SinkSharp.Benchmarks;

/// <summary>
/// Backpressure, head-to-head against Serilog.Sinks.Async specifically —
/// the configuration Serilog itself recommends for exactly this scenario.
/// </summary>
[Config(typeof(AsyncWrapperConfig))]
[MemoryDiagnoser]
public class AsyncWrapperBackpressureBenchmark
{
    private SinkSharpLogger _sinkSharpSlow     = null!;
    private Serilog.ILogger _serilogPlainSlow  = null!;
    private Serilog.ILogger _serilogAsyncSlow  = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sinkSharpSlow = SinkSharpBuilder
            .Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(new DelaySink(delayMs: 10))
            .BuildLogger("Bench.SinkSharp.Slow");

        // Serilog, no wrapper — the caller runs the sink's delay synchronously.
        _serilogPlainSlow = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Sink(new SerilogDelaySink(delayMs: 10))
            .CreateLogger();

        // Serilog, wrapped in Serilog.Sinks.Async — the configuration
        // Serilog's own docs recommend for a slow/non-batching sink.
        // Default bufferSize (10,000) left unset to match the package default.
        _serilogAsyncSlow = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Async(a => a.Sink(new SerilogDelaySink(delayMs: 10)))
            .CreateLogger();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        (_serilogPlainSlow as IDisposable)?.Dispose();
        (_serilogAsyncSlow as IDisposable)?.Dispose();
    }

    [Benchmark(Baseline = true, Description = "SinkSharp — 10ms slow sink (caller must not block)")]
    public void Log_SinkSharp_Slow()
        => _sinkSharpSlow.Log(LogLevel.Information, "Event {Id}", 1);

    [Benchmark(Description = "Serilog, no wrapper — 10ms slow sink (caller blocks)")]
    public void Log_Serilog_Plain_Slow()
        => _serilogPlainSlow.Information("Event {Id}", 1);

    [Benchmark(Description = "Serilog + Serilog.Sinks.Async — 10ms slow sink (caller should not block)")]
    public void Log_Serilog_AsyncWrapped_Slow()
        => _serilogAsyncSlow.Information("Event {Id}", 1);
}

/// <summary>
/// Concurrency — N threads log simultaneously against a NullSink-equivalent
/// (no artificial delay). Serilog.Sinks.Async uses one shared queue and one
/// background thread for the wrapped sink regardless of thread count;
/// SinkSharp stripes across min(CPUCount, 16) channels. This isolates that
/// architectural difference from the per-call-latency question answered by
/// <see cref="AsyncWrapperBackpressureBenchmark"/> above.
/// </summary>
/// <summary>
/// IMPORTANT — read the drop counts in the console log before trusting any
/// Mean/Max/Ratio column here. Both sides are bounded (SinkSharp: 50,000
/// default capacity, now one undivided stripe; Serilog.Sinks.Async: 10,000
/// default bufferSize) and both drop on overflow — SinkSharp's Info-level
/// events use the same DropOldest-bounded path as everything except
/// Error/Critical, so this benchmark's Information-level traffic is NOT
/// covered by SinkSharp's never-drop guarantee either. On a 2-core CI runner
/// under 32 producer threads hammering a NullSink, it is entirely possible
/// for ONE side to finish "faster" simply because its single background
/// drain thread fell behind and started silently discarding load that the
/// other side's queue genuinely absorbed and delivered — a faster Mean in
/// that case would reward less work done, not more throughput. [GlobalCleanup]
/// now prints both sides' Enqueued/Processed/Dropped (SinkSharp via
/// AsyncLogQueue's own counters; Serilog via the same CapturingAsyncMonitor
/// used in AsyncWrapperDeliveryGuaranteeBenchmark) so that question can
/// actually be answered from evidence instead of assumed from timing alone.
/// </summary>
[Config(typeof(AsyncWrapperConcurrentConfig))]
[MemoryDiagnoser]
[ThreadingDiagnoser]
public class AsyncWrapperConcurrencyBenchmark
{
    [Params(1, 8, 32)]
    public int ThreadCount { get; set; }

    private AsyncLogQueue         _sinkSharpQueue = null!;
    private SinkSharpLogger       _sinkSharp      = null!;
    private Serilog.ILogger       _serilogAsync   = null!;
    private CapturingAsyncMonitor _serilogMonitor = null!;

    [GlobalSetup]
    public void Setup()
    {
        var builder = SinkSharpBuilder
            .Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(new NullSinkNoOp());
        _sinkSharpQueue = builder.GetQueue();
        _sinkSharp      = builder.BuildLogger("Bench.AsyncWrapper.Concurrent.SinkSharp");

        _serilogMonitor = new CapturingAsyncMonitor();
        _serilogAsync = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Async(a => a.Sink(new SerilogNullSink()), monitor: _serilogMonitor)
            .CreateLogger();
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        // Drain SinkSharp fully before reading its counters, same reasoning
        // as AsyncWrapperDeliveryGuaranteeBenchmark.Cleanup(). Dispose()
        // likewise blocks until Serilog.Sinks.Async's background thread has
        // finished draining, so both sides' numbers below are final counts
        // for every invocation/iteration this ThreadCount case ran, not a
        // snapshot mid-drain.
        await _sinkSharpQueue.DrainAndStopAsync(TimeSpan.FromSeconds(30));
        (_serilogAsync as IDisposable)?.Dispose();

        var inspector = _serilogMonitor.Inspector;
        Console.WriteLine();
        Console.WriteLine($"╔══ CONCURRENCY DROP-COUNT SUMMARY — ThreadCount={ThreadCount,2} (all iterations combined) ══╗");
        Console.WriteLine(
            $"║  SinkSharp   Enqueued={_sinkSharpQueue.TotalEnqueued,8}  Processed={_sinkSharpQueue.TotalProcessed,8}  Dropped={_sinkSharpQueue.TotalDropped,7}");
        Console.WriteLine(
            $"║  Serilog     DroppedMessagesCount={(inspector?.DroppedMessagesCount ?? -1),8}  " +
            $"Count={(inspector?.Count ?? -1),4}  BufferSize={(inspector?.BufferSize ?? -1),6}" +
            (inspector is null ? "  (monitor never started)" : ""));
        Console.WriteLine("╚═══════════════════════════════════════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    [Benchmark(Baseline = true, Description = "SinkSharp — N threads, striped queue")]
    public void SinkSharp_Concurrent()
    {
        var tasks = new Task[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var tid = t;
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < 1000; i++)
                    _sinkSharp.Log(LogLevel.Information, "Thread {ThreadId} event {EventNum}", tid, i);
            });
        }
        Task.WaitAll(tasks);
    }

    [Benchmark(Description = "Serilog + Serilog.Sinks.Async — N threads, single shared queue")]
    public void Serilog_AsyncWrapped_Concurrent()
    {
        var tasks = new Task[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var tid = t;
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < 1000; i++)
                    _serilogAsync.Information("Thread {ThreadId} event {EventNum}", tid, i);
            });
        }
        Task.WaitAll(tasks);
    }

    // ColdStart, not the throughput job this originally used. Two independent
    // reasons, confirmed 2026-11-22 from a real (non-CI) 14-core-machine run:
    //
    // 1. Console-capture bug: with the default throughput job (what this had
    //    before — InvocationCount=16/UnrollFactor=16, one shared process for
    //    all 10 iterations), [GlobalCleanup]'s own Console.WriteLine lines
    //    (the "CONCURRENCY DROP-COUNT SUMMARY" box) never made it into the
    //    benchmark's console log at all — grep for "DROP-COUNT" across a full
    //    run found zero matches for any of the 6 ThreadCount×Method cases,
    //    even though AsyncWrapperDeliveryGuaranteeBenchmark's own near-
    //    identical async-Task Cleanup() printed its box reliably every single
    //    time. The difference is ColdStart: that benchmark already used it.
    //    BenchmarkDotNet's host/child pipe protocol appears to stop reading
    //    the child's stdout right after the standard per-iteration "// GC:" /
    //    "// Threading:" trailer when there's no ColdStart process boundary
    //    to signal "this iteration — including its cleanup — is fully done,
    //    flush and wait for more." Without ColdStart, the drop-count
    //    instrumentation this class exists to provide is silently lost.
    // 2. Same cross-iteration accumulation confound DeliveryGuaranteeConfig
    //    was built to avoid: one shared queue/logger across all 10 iterations
    //    means later iterations start from whatever backlog earlier ones left
    //    behind, which is exactly the kind of state-leak that makes a timing
    //    comparison unreliable.
    //
    // Each iteration's "op" is already a complete, self-contained burst
    // (ThreadCount threads × 1000 events, then Task.WaitAll) — InvocationCount=1
    // doesn't change what's measured, only that each iteration gets a fresh
    // process, a fresh queue, and a cleanup whose console output actually
    // reaches this log.
    private sealed class AsyncWrapperConcurrentConfig : ManualConfig
    {
        public AsyncWrapperConcurrentConfig()
        {
            AddJob(Job.Default
                .WithStrategy(RunStrategy.ColdStart)
                .WithWarmupCount(2)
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
/// Guaranteed-delivery under overflow — deliberately small capacity on both
/// sides. SinkSharp's Error/Critical events use a separate unbounded channel
/// and are never dropped. Serilog.Sinks.Async has one shared bounded buffer
/// for every level — once it's full, a Fatal/Error event is dropped exactly
/// like an Information event would be, unless `blockWhenFull: true` is set
/// (which trades the drop for caller blocking instead).
///
/// IMPORTANT — why this uses <see cref="DeliveryGuaranteeConfig"/> instead of
/// the shared <see cref="AsyncWrapperConfig"/>: SinkSharp's Error/Critical
/// channel is deliberately unbounded and never drops. With the default
/// adaptive job (what this class originally had — no [Config] at all, so it
/// fell back to DefaultJob's throughput-style pilot/warmup/actual scaling),
/// [GlobalSetup] builds ONE queue for the ENTIRE BenchmarkDotNet run, and
/// every one of the (eventually 1000+) invocations of
/// <see cref="Burst_SinkSharp_Errors"/> dumps another 800 events onto
/// whatever hasn't drained yet from every invocation before it — draining is
/// rate-limited by the 2 ms DelaySink, so the backlog compounds without
/// bound across iterations. In CI this produced per-iteration times growing
/// geometrically (679 µs → 6.76 ms over 19 iterations) with the wall-clock
/// gap between iterations stretching from seconds to 29 minutes — a memory
/// pressure/GC death spiral from an ever-growing unbounded queue — and the
/// job was eventually killed by the runner after sitting stuck on this one
/// benchmark for over 80 minutes, never producing a result.
/// RunStrategy.ColdStart + InvocationCount=1 (same pattern as
/// EndToEndDurabilityBenchmark's E2EConfig) runs each iteration in its own
/// fresh OS process, so [GlobalSetup]/[GlobalCleanup] — including the
/// DrainAndStopAsync call below — effectively happen once per iteration
/// instead of once for the whole run. No backlog can carry over between
/// iterations, and the measured time covers only the burst's Task.WaitAll,
/// not the drain.
///
/// Drop counts (2026-11-22): the original version of this class only
/// produced the burst and left reading each side's drop count as a "manual
/// step" in a comment. <see cref="Cleanup"/> now reads and prints both
/// numbers itself: SinkSharp's <c>AsyncLogQueue.TotalDropped</c> directly,
/// and Serilog.Sinks.Async's via a <see cref="CapturingAsyncMonitor"/>
/// passed as the <c>monitor:</c> argument to <c>WriteTo.Async(...)</c> —
/// that is the only way <c>Serilog.Async.IAsyncLogEventSinkInspector</c>
/// (and its <c>DroppedMessagesCount</c>) is exposed at all; there is no
/// other public API to read it from.
/// </summary>
[Config(typeof(DeliveryGuaranteeConfig))]
[MemoryDiagnoser]
public class AsyncWrapperDeliveryGuaranteeBenchmark
{
    private AsyncLogQueue   _sinkSharpQueue  = null!;
    private SinkSharpLogger _sinkSharpLogger = null!;
    private Serilog.ILogger _serilogAsync    = null!;
    private CapturingAsyncMonitor _serilogMonitor = null!;

    // Small capacity on both sides, and a slow downstream sink, so a burst
    // of concurrent Error-level events genuinely overflows the buffer.
    private const int SmallCapacity = 50;
    private const int ProducerThreads = 16;
    private const int EventsPerThread = 50; // 800 events total vs. 50 capacity

    [GlobalSetup]
    public void Setup()
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(new DelaySink(delayMs: 2))
            .QueueCapacity(SmallCapacity);
        _sinkSharpQueue  = builder.GetQueue();
        _sinkSharpLogger = builder.BuildLogger("Bench.DeliveryGuarantee.SinkSharp");

        // The monitor is how Serilog.Sinks.Async's own buffer stats — including
        // DroppedMessagesCount — are exposed at all: there is no other API to
        // read them from. See the class doc comment below for why this is now
        // wired up instead of being left as "read it yourself" in a comment.
        _serilogMonitor = new CapturingAsyncMonitor();
        _serilogAsync = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Async(a => a.Sink(new SerilogDelaySink(delayMs: 2)),
                bufferSize: SmallCapacity,
                monitor: _serilogMonitor)
            .CreateLogger();
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await _sinkSharpQueue.DrainAndStopAsync(TimeSpan.FromSeconds(10));

        // Dispose() blocks until Serilog.Sinks.Async's background thread has
        // finished draining, so the inspector's counters are final by the
        // time this returns — read them straight after, not before.
        (_serilogAsync as IDisposable)?.Dispose();

        var inspector = _serilogMonitor.Inspector;
        Console.WriteLine();
        Console.WriteLine("╔══════════════════════════════════════════════════════════════════════════╗");
        Console.WriteLine("║        DELIVERY-GUARANTEE SUMMARY — THIS CASE ONLY (burst = " +
                           $"{ProducerThreads * EventsPerThread,4} events, capacity = {SmallCapacity,3})     ║");
        Console.WriteLine("╠══════════════════════════════════════════════════════════════════════════╣");
        Console.WriteLine(
            $"║  SinkSharp   Enqueued={_sinkSharpQueue.TotalEnqueued,5}  Processed={_sinkSharpQueue.TotalProcessed,5}  " +
            $"Dropped={_sinkSharpQueue.TotalDropped,4} (Error/Critical: never dropped by design)          ║");
        Console.WriteLine(
            $"║  Serilog     DroppedMessagesCount={(inspector?.DroppedMessagesCount ?? -1),5}  " +
            $"Count={(inspector?.Count ?? -1),4}  BufferSize={(inspector?.BufferSize ?? -1),4}" +
            (inspector is null ? "  (monitor never started — this run didn't log via Serilog)      ║" : "                                ║"));
        Console.WriteLine("╚══════════════════════════════════════════════════════════════════════════╝");
        Console.WriteLine();
    }

    /// <summary>
    /// Fires a burst of concurrent Error-level events against a capacity far
    /// smaller than the burst, for both loggers. <see cref="Cleanup"/> prints
    /// SinkSharp's <c>TotalDropped</c> (expected: 0 for Error/Critical, by
    /// design) next to Serilog.Sinks.Async's own
    /// <c>IAsyncLogEventSinkInspector.DroppedMessagesCount</c> for the same
    /// run — read both numbers from the console output, not from this
    /// method's return value or BenchmarkDotNet's own Mean/Max columns, which
    /// only measure how long the burst took to enqueue.
    /// </summary>
    [Benchmark(Baseline = true, Description = "SinkSharp — burst of Error events vs. small capacity")]
    public void Burst_SinkSharp_Errors()
    {
        var tasks = new Task[ProducerThreads];
        for (var t = 0; t < ProducerThreads; t++)
        {
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < EventsPerThread; i++)
                    _sinkSharpLogger.Log(LogLevel.Error, "Burst error {Id}", i);
            });
        }
        Task.WaitAll(tasks);
    }

    [Benchmark(Description = "Serilog + Serilog.Sinks.Async — burst of Error events vs. small bufferSize")]
    public void Burst_Serilog_AsyncWrapped_Errors()
    {
        var tasks = new Task[ProducerThreads];
        for (var t = 0; t < ProducerThreads; t++)
        {
            tasks[t] = Task.Run(() =>
            {
                for (var i = 0; i < EventsPerThread; i++)
                    _serilogAsync.Error("Burst error {Id}", i);
            });
        }
        Task.WaitAll(tasks);
    }
}

// ── Shared benchmark config ─────────────────────────────────────────────────

internal sealed class AsyncWrapperConfig : ManualConfig
{
    public AsyncWrapperConfig()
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

/// <summary>
/// ColdStart + InvocationCount=1, one fresh OS process per iteration — see
/// the doc comment on <see cref="AsyncWrapperDeliveryGuaranteeBenchmark"/>
/// for why this class cannot safely share <see cref="AsyncWrapperConfig"/>'s
/// adaptive-throughput job.
/// </summary>
internal sealed class DeliveryGuaranteeConfig : ManualConfig
{
    public DeliveryGuaranteeConfig()
    {
        AddJob(Job.Default
            .WithStrategy(RunStrategy.ColdStart)
            .WithWarmupCount(1)
            .WithIterationCount(5)
            .WithInvocationCount(1)
            .WithUnrollFactor(1));

        AddColumn(StatisticColumn.Max);
        AddDiagnoser(MemoryDiagnoser.Default);
    }
}

/// <summary>
/// Minimal <see cref="IAsyncLogEventSinkMonitor"/> that just holds on to the
/// <see cref="IAsyncLogEventSinkInspector"/> Serilog.Sinks.Async hands it, so
/// <see cref="AsyncWrapperDeliveryGuaranteeBenchmark.Cleanup"/> can read
/// <c>DroppedMessagesCount</c>/<c>Count</c>/<c>BufferSize</c> off it after
/// the run. This is the only way those counters are exposed — there is no
/// other public API on <c>ILogger</c> to get at them.
/// </summary>
internal sealed class CapturingAsyncMonitor : IAsyncLogEventSinkMonitor
{
    public IAsyncLogEventSinkInspector? Inspector { get; private set; }

    public void StartMonitoring(IAsyncLogEventSinkInspector inspector) => Inspector = inspector;

    // Intentionally a no-op: the inspector's counters stay readable after
    // Dispose() drains the sink, which is when Cleanup() actually reads them.
    public void StopMonitoring(IAsyncLogEventSinkInspector inspector) { }
}

// ── Test sinks ───────────────────────────────────────────────────────────────

/// <summary>SinkSharp sink with a configurable fixed delay — mirrors the
/// existing SlowSink used elsewhere in this benchmark suite.</summary>
internal sealed class DelaySink : SinkSharp.Core.Abstractions.ISink
{
    private readonly int _delayMs;
    public DelaySink(int delayMs) => _delayMs = delayMs;
    public string Name => "Delay";
    public async ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        => await Task.Delay(_delayMs, ct);
    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}

internal sealed class NullSinkNoOp : SinkSharp.Core.Abstractions.ISink
{
    public string Name => "NullNoOp";
    public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        => ValueTask.CompletedTask;
    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}

/// <summary>Serilog <see cref="ILogEventSink"/> with a configurable fixed
/// delay — the Serilog-side equivalent of <see cref="DelaySink"/>, so both
/// loggers pay the same simulated I/O cost on their background/caller
/// thread.</summary>
internal sealed class SerilogDelaySink : ILogEventSink
{
    private readonly int _delayMs;
    public SerilogDelaySink(int delayMs) => _delayMs = delayMs;
    public void Emit(Serilog.Events.LogEvent logEvent) => Thread.Sleep(_delayMs);
}

internal sealed class SerilogNullSink : ILogEventSink
{
    public void Emit(Serilog.Events.LogEvent logEvent) { }
}
