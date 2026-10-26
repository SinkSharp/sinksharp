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
