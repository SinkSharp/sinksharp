using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Pipeline;
using SinkSharp.Core.Queue;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for AsyncLogQueue — the core async channel queue.
/// Enqueue/drain/stats/drop/critical-never-dropped/dispose.
/// </summary>
public sealed class AsyncLogQueueTests
{
    // ── Basic enqueue + drain ──────────────────────────────────────────────────

    [Fact]
    public async Task Enqueue_EventProcessedByPipeline()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured);

        q.Enqueue(MakeEvent(LogLevel.Information, "hello"));
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(2));

        captured.Should().ContainSingle(m => m.Contains("hello"));
    }

    [Fact]
    public async Task Enqueue_MultipleEvents_AllProcessed()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 1000);

        for (var i = 0; i < 50; i++)
            q.Enqueue(MakeEvent(LogLevel.Information, $"msg-{i}"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(3));

        captured.Should().HaveCount(50);
    }

    // ── Stats ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TotalEnqueued_IncrementsOnEnqueue()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured);

        q.Enqueue(MakeEvent(LogLevel.Information, "a"));
        q.Enqueue(MakeEvent(LogLevel.Information, "b"));

        q.TotalEnqueued.Should().Be(2);
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task TotalProcessed_MatchesEnqueuedAfterDrain()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 1000);

        for (var i = 0; i < 20; i++)
            q.Enqueue(MakeEvent(LogLevel.Information, $"msg-{i}"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(3));

        q.TotalProcessed.Should().Be(q.TotalEnqueued,
            "all enqueued events should be processed after drain");
    }

    [Fact]
    public async Task TotalDropped_ZeroWhenCapacityNotExceeded()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 10_000);

        for (var i = 0; i < 10; i++)
            q.Enqueue(MakeEvent(LogLevel.Information, $"msg-{i}"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(2));
        q.TotalDropped.Should().Be(0);
    }

    [Fact]
    public async Task PendingCount_ZeroAfterDrain()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 1000);

        for (var i = 0; i < 10; i++)
            q.Enqueue(MakeEvent(LogLevel.Information, $"msg-{i}"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(3));
        q.PendingCount.Should().Be(0);
    }

    [Fact]
    public async Task PendingCount_NeverNegative()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 1000);

        // Drain before anything is enqueued
        q.PendingCount.Should().BeGreaterThanOrEqualTo(0,
            "PendingCount must never go negative");
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(1));
    }

    // ── Critical channel — never dropped ──────────────────────────────────────

    [Fact]
    public async Task Enqueue_CriticalEvents_NeverDropped()
    {
        // Use tiny capacity so normal events would be dropped,
        // but Error/Critical must get through on the unbounded channel
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 1);

        for (var i = 0; i < 20; i++)
            q.Enqueue(MakeEvent(LogLevel.Critical, $"critical-{i}"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(3));

        captured.Count(m => m.Contains("critical"))
            .Should().Be(20, "Critical events use an unbounded channel and must never be dropped");
    }

    [Fact]
    public async Task Enqueue_ErrorEvents_NeverDropped()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 1);

        for (var i = 0; i < 20; i++)
            q.Enqueue(MakeEvent(LogLevel.Error, $"error-{i}"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(3));

        captured.Count(m => m.Contains("error"))
            .Should().Be(20, "Error events use an unbounded channel and must never be dropped");
    }

    // ── Drain-cancellation race — no duplicate sink delivery ───────────────────

    [Fact]
    public async Task DrainAndStopAsync_CancelsMidFanOut_DeliversEveryEventExactlyOnceToEverySink()
    {
        // Regression test for a race where a fast sink (e.g. Console) and a slow
        // sink (e.g. a webhook HTTP call) are fanned out together for the same
        // event: if DrainAndStopAsync's cancellation fires while the slow sink is
        // still in flight, the fast sink has already run synchronously the moment
        // its EmitAsync was called — before any await.
        //
        // An earlier draft of this fix awaited the whole fan-out together
        // via Task.WhenAll, so the slow sink's cancellation aborted the WHOLE event,
        // which the drain's cancellation handler then replayed from scratch — firing
        // the already-completed fast sink a SECOND time for that one event. That gap
        // is what this test now closes: LogPipeline.ProcessAsync awaits each sink's
        // task individually and only retries the sink(s) that were genuinely cut
        // short by cancellation, never one that already completed. Every event must
        // now reach every sink EXACTLY once — no exceptions, not even the one
        // straddling the cancellation boundary.
        var delivered = new System.Collections.Concurrent.ConcurrentBag<string>();
        var fastSink  = new RecordingSink(delivered);
        var slowSink  = new SlowCancellableSink(delayMs: 500);

        var pipeline = new LogPipeline(LogLevel.Trace, [], [fastSink, slowSink], new DefaultFormatter());
        await using var q = new AsyncLogQueue(pipeline, capacity: 1000);

        // Critical/Error events share one unbounded channel and one drainer, so
        // these land in the same batch as the in-flight one below.
        q.Enqueue(MakeEvent(LogLevel.Critical, "evt-0"));
        q.Enqueue(MakeEvent(LogLevel.Error, "evt-1"));
        q.Enqueue(MakeEvent(LogLevel.Error, "evt-2"));

        await q.DrainAndStopAsync(TimeSpan.FromSeconds(5));

        var counts = delivered.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        // Nothing may be lost — every enqueued event is delivered.
        counts.Keys.Should().BeEquivalentTo(["evt-0", "evt-1", "evt-2"],
            "every enqueued event must still be delivered, even the one in flight at shutdown");

        // And nothing may be duplicated — not even the event straddling cancellation.
        counts.Values.Should().OnlyContain(c => c == 1,
            "every event must reach the fast sink exactly once, including the one that was " +
            "genuinely in flight on the slow sink when DrainAndStopAsync's cancellation fired");
    }

    private sealed class RecordingSink(System.Collections.Concurrent.ConcurrentBag<string> messages) : ISink
    {
        public string Name => "Recording";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            messages.Add(e.MessageTemplate);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class SlowCancellableSink(int delayMs) : ISink
    {
        public string Name => "SlowCancellable";
        public async ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            // Models a real slow sink (e.g. a webhook HTTP call): it completes on its
            // own given enough time, but can also be cut short early by cancellation.
            // A sink that could NEVER complete without an external cancellation signal
            // isn't realistic — every real I/O call eventually finishes or times out
            // on its own. That matters here because DrainAndStopAsync's cancellation
            // handler deliberately retries any still-pending item with
            // CancellationToken.None (so the retry itself can't be cancelled) — a sink
            // that only ever unblocks via cancellation would make that retry hang
            // forever instead of completing promptly.
            await Task.Delay(delayMs, ct);
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    [Fact]
    public async Task DrainAndStopAsync_CancelsMidSingleSink_NeverLosesTheInFlightEvent()
    {
        // Regression test for a single-sink pipeline where the event being processed
        // right when DrainAndStopAsync's cancellation fires is NOT fanned out across
        // several sinks — it's just one sink's own call, still in flight. That event
        // must still be delivered exactly once; it must never be silently dropped.
        // (This is the exact shape QueueDepthBenchmark's SinkDelayMs=5 case exercises,
        // and an earlier version of this fix caused it to drop events outright.)
        var delivered = new System.Collections.Concurrent.ConcurrentBag<string>();
        var sink = new DelayThenRecordSink(delayMs: 50, delivered);

        var pipeline = new LogPipeline(LogLevel.Trace, [], [sink], new DefaultFormatter());
        await using var q = new AsyncLogQueue(pipeline, capacity: 1000);

        const int count = 5;
        for (var i = 0; i < count; i++)
            q.Enqueue(MakeEvent(LogLevel.Critical, $"evt-{i}"));

        // Calling this immediately after Enqueue gives the drainer very little time to
        // get ahead of the cancellation, so at least one event is very likely still
        // in flight inside the sink's delay when cancellation fires.
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(5));

        delivered.Should().HaveCount(count, "every enqueued event must be delivered — " +
            "none may be lost just because it was still in flight at shutdown");
    }

    private sealed class DelayThenRecordSink(int delayMs, System.Collections.Concurrent.ConcurrentBag<string> messages) : ISink
    {
        public string Name => "DelayThenRecord";
        public async ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            await Task.Delay(delayMs, ct);
            messages.Add(e.MessageTemplate);
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    // ── Rescue-queue removal regression — events NEVER pulled off the channel ──

    [Fact]
    public async Task DrainAndStopAsync_CancelsWhileEventsStillSitInChannel_NeverLosesThem()
    {
        // This is the specific scenario the old "rescue queue" (a parallel
        // ConcurrentQueue mirroring every Enqueue()) existed to protect, and the
        // one DrainAndStopAsync_CancelsMidSingleSink_NeverLosesTheInFlightEvent
        // (above) does NOT cover: that test only exercises events already pulled
        // into DrainAsync's local `batch` list when cancellation fires. This test
        // forces a much larger burst — more than DrainAsync's MaxBatchSize (512)
        // single-stripe capacity — so a large tail of events is still sitting
        // UNTOUCHED in the channel's own internal buffer (never TryRead at all)
        // when DrainAndStopAsync's cancellation fires mid-way through the first
        // batch. Those events are recovered by DrainAndStopAsync's step 2 reading
        // directly off the channel's own reader (ChannelReader.TryRead), now that
        // the parallel mirror is gone. If that direct-read recovery were ever
        // unsafe, this test would show missing or duplicated events.
        // Every one of `total` events ultimately pays `delayMs` sequentially — one
        // drainer, no parallelism across the batch/OCE-handler/rescue-drain paths —
        // so runtime is ~total × delayMs regardless of which path recovers each
        // event. Sized to comfortably exceed MaxBatchSize (512, leaving a real
        // unread tail) and still force cancellation mid-first-batch (50ms cutoff
        // lands around event #17 of the first 512 at 3ms each), without the
        // original 2,000×5ms≈10s per test.
        const int total   = 1_000; // » MaxBatchSize (512), guarantees a real unread tail
        const int delayMs = 3;     // slow enough that cancellation reliably fires mid-batch

        var delivered = new System.Collections.Concurrent.ConcurrentBag<string>();
        var sink      = new DelayThenRecordSink(delayMs, delivered);
        var pipeline  = new LogPipeline(LogLevel.Trace, [], [sink], new DefaultFormatter());
        var q         = new AsyncLogQueue(pipeline, capacity: total * 2);

        for (var i = 0; i < total; i++)
            q.Enqueue(MakeEvent(LogLevel.Critical, $"evt-{i}"));

        // Give the drainer just enough time to start its first batch (and be deep
        // inside it) before cancelling — enough of the events must still be
        // untouched in the channel for this to actually exercise the direct-read
        // recovery path rather than the already-covered in-batch path.
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(10));

        var counts = delivered.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        counts.Should().HaveCount(total,
            "every event must be delivered, including the large tail that was still " +
            "sitting in the channel's own buffer — never pulled into any batch — when " +
            "cancellation fired");
        counts.Values.Should().OnlyContain(c => c == 1,
            "no event may be delivered twice");
        q.TotalProcessed.Should().Be(total);
        q.TotalDropped.Should().Be(0, "Critical events must never be dropped");

        await q.DisposeAsync();
    }

    [Fact]
    public async Task DrainAndStopAsync_CancelsWhileEventsStillSitInChannel_NonCriticalAlsoNeverLost()
    {
        // Same scenario as above, but for Information-level events on the bounded
        // striped path (not the unbounded critical channel) — exercises the
        // per-stripe occupancy bookkeeping's direct-decrement path in the new
        // channel-based rescue drain, not just the critical-channel path.
        const int total   = 1_000;
        const int delayMs = 3;

        var delivered = new System.Collections.Concurrent.ConcurrentBag<string>();
        var sink      = new DelayThenRecordSink(delayMs, delivered);
        var pipeline  = new LogPipeline(LogLevel.Trace, [], [sink], new DefaultFormatter());
        // Large capacity so nothing is dropped by DropOldest — this test is about
        // recovering what's genuinely still queued, not about overflow behavior.
        // All `total` events come from this one test-method thread, which
        // GetThreadStripe() pins to exactly ONE stripe for its lifetime — so that
        // single stripe, not the queue's nominal total capacity, is what must hold
        // all of them. With up to 16 stripes (Math.Min(ProcessorCount, 16) on any
        // machine with 3+ cores), `capacity / stripeCount` must still clear `total`
        // per stripe, so size generously off the worst case (16 stripes) rather
        // than off `total` itself.
        var q = new AsyncLogQueue(pipeline, capacity: total * 16 + 1000);

        for (var i = 0; i < total; i++)
            q.Enqueue(MakeEvent(LogLevel.Information, $"evt-{i}"));

        await Task.Delay(50, TestContext.Current.CancellationToken);
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(10));

        var counts = delivered.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        counts.Should().HaveCount(total,
            "every Information-level event must be delivered, including the tail still " +
            "sitting in the channel when cancellation fired");
        counts.Values.Should().OnlyContain(c => c == 1, "no event may be delivered twice");
        q.TotalProcessed.Should().Be(total);
        q.TotalDropped.Should().Be(0, "capacity was generous — nothing should overflow");

        await q.DisposeAsync();
    }

    // ── Dispose ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Enqueue_AfterDispose_IsSilentlyIgnored()
    {
        var captured = new List<string>();
        var q = MakeQueue(captured);
        await q.DisposeAsync();

        // Should not throw
        var act = () => { q.Enqueue(MakeEvent(LogLevel.Information, "after dispose")); };
        act.Should().NotThrow();
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent()
    {
        var captured = new List<string>();
        var q = MakeQueue(captured);

        await q.DisposeAsync();
        var act = async () => await q.DisposeAsync();
        await act.Should().NotThrowAsync("DisposeAsync must be safe to call multiple times");
    }

    // ── Concurrency ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Enqueue_ConcurrentProducers_AllEventsProcessed()
    {
        var captured = new List<string>();
        await using var q = MakeQueue(captured, capacity: 10_000);
        const int threads   = 8;
        const int perThread = 50;

        var tasks = Enumerable.Range(0, threads)
            .Select(t => Task.Run(() =>
            {
                for (var i = 0; i < perThread; i++)
                    q.Enqueue(MakeEvent(LogLevel.Information, $"t{t}-{i}"));
            })).ToArray();

        await Task.WhenAll(tasks);
        await q.DrainAndStopAsync(TimeSpan.FromSeconds(5));

        captured.Should().HaveCount(threads * perThread,
            "all events from concurrent producers must be processed");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static AsyncLogQueue MakeQueue(List<string> captured, int capacity = 1000)
    {
        var sink     = new MessageCaptureSink(captured);
        var pipeline = new LogPipeline(LogLevel.Trace, [], [sink], new DefaultFormatter());
        return new AsyncLogQueue(pipeline, capacity);
    }

    private static LogEvent MakeEvent(LogLevel level, string message)
        => new(level, message, [], null, "Test");

    private sealed class MessageCaptureSink(List<string> messages) : ISink
    {
        public string Name => "MessageCapture";
        private readonly object _lock = new();
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            lock (_lock) messages.Add(e.MessageTemplate);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
