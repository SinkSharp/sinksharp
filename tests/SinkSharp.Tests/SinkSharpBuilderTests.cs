using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for SinkSharpBuilder — configuration, level resolution, sink pipeline.
/// </summary>
[Collection("GlobalLevel")]
public sealed class SinkSharpBuilderTests : IDisposable
{
    public SinkSharpBuilderTests()
        => SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None); // guard against parallel test leakage

    public void Dispose()
        => SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None); // restore after each test

    // ── Level resolution ───────────────────────────────────────────────────────

    [Fact]
    public void ResolveLevelForCategory_NoOverrides_UsesGlobalLevel()
    {
        var builder = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Warning);
        builder.ResolveLevelForCategory("MyApp.Service")
               .Should().Be(LogLevel.Warning);
    }

    [Fact]
    public void ResolveLevelForCategory_ExactPrefix_UsesOverride()
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .MinimumLevelFor("Microsoft", LogLevel.Warning);

        builder.ResolveLevelForCategory("Microsoft.AspNetCore")
               .Should().Be(LogLevel.Warning);
    }

    [Fact]
    public void ResolveLevelForCategory_LongestPrefixWins()
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .MinimumLevelFor("Microsoft", LogLevel.Warning)
            .MinimumLevelFor("Microsoft.AspNetCore", LogLevel.Error);

        builder.ResolveLevelForCategory("Microsoft.AspNetCore.Routing")
               .Should().Be(LogLevel.Error, "longer prefix is more specific");
    }

    [Fact]
    public void ResolveLevelForCategory_NoMatchingPrefix_UsesGlobal()
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .MinimumLevelFor("Microsoft", LogLevel.Warning);

        builder.ResolveLevelForCategory("MyApp.Orders")
               .Should().Be(LogLevel.Debug);
    }

    [Fact]
    public void ResolveLevelForCategory_CaseInsensitive()
    {
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .MinimumLevelFor("microsoft", LogLevel.Warning);

        builder.ResolveLevelForCategory("Microsoft.AspNetCore")
               .Should().Be(LogLevel.Warning);
    }

    // ── Logger creation ────────────────────────────────────────────────────────

    [Fact]
    public async Task BuildLogger_ReturnsWorkingLogger()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(sink);

        var logger = builder.BuildLogger("MyApp");
        logger.Log(LogLevel.Information, "Test message");

        await Task.Delay(200, CancellationToken.None);
        captured.Should().NotBeEmpty();

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task BuildLogger_IsEnabled_RespectsMinimumLevel()
    {
        // Reset global runtime level — DynamicLevelTests may have left it at Debug
        // because xunit.v3 runs test classes in parallel by default.
        SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None);

        var builder = SinkSharpBuilder.Create().MinimumLevel(LogLevel.Warning);
        var logger  = builder.BuildLogger("Test");

        logger.IsEnabled(LogLevel.Debug).Should().BeFalse();
        logger.IsEnabled(LogLevel.Information).Should().BeFalse();
        logger.IsEnabled(LogLevel.Warning).Should().BeTrue();
        logger.IsEnabled(LogLevel.Error).Should().BeTrue();

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task BuildLogger_BelowMinLevel_EventNotEnqueued()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Error)
            .WriteTo(sink);

        var logger = builder.BuildLogger("Test");
        logger.Log(LogLevel.Information, "Should be dropped");
        logger.Log(LogLevel.Warning,     "Also dropped");

        await Task.Delay(200, CancellationToken.None);
        captured.Should().BeEmpty("events below minimum level should not be enqueued");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task GetQueue_MultipleCalls_ReturnsSameInstance()
    {
        var builder = SinkSharpBuilder.Create();
        var q1 = builder.GetQueue();
        var q2 = builder.GetQueue();

        object.ReferenceEquals(q1, q2).Should().BeTrue("queue is created once and reused");
        await q1.DisposeAsync();
    }

    // ── Enricher integration ───────────────────────────────────────────────────

    [Fact]
    public async Task WithEnvironment_StampsAllEvents()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create()
            .WithEnvironment("TestApp", "Production")
            .WriteTo(sink);

        builder.BuildLogger("Cat").Log(LogLevel.Information, "msg");
        await Task.Delay(200, CancellationToken.None);

        captured[0].Properties["AppName"].Should().Be("TestApp");
        captured[0].Properties["Environment"].Should().Be("Production");
        captured[0].Properties.Should().ContainKey("MachineName");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task WithCorrelationId_PropagatesFromCallerThread()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create()
            .WithCorrelationId()
            .WriteTo(sink);
        var logger = builder.BuildLogger("Cat");

        CorrelationContext.Current = "test-corr";
        logger.Log(LogLevel.Information, "msg");
        CorrelationContext.Current = null;

        await Task.Delay(200, CancellationToken.None);
        captured[0].Properties["CorrelationId"].Should().Be("test-corr");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task WithPiiMasking_MasksEmailInProperties()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create()
            .WithPiiMasking()
            .WriteTo(sink);
        var logger = builder.BuildLogger("Cat");

        logger.Log(LogLevel.Information, "User {Email} logged in", "alice@example.com");
        await Task.Delay(200, CancellationToken.None);

        captured[0].Properties["Email"].Should().NotBe("alice@example.com");
        captured[0].Properties["Email"].Should().Be("***@***.***");

        await builder.GetQueue().DisposeAsync();
    }

    // ── BeginScope ──────────────────────────────────────────────────────────────
    //
    // Regression coverage for a bug where ScopeDisposable captured the AsyncLocal stack's
    // depth *after* BeginScope pushed the scope's keys instead of before. Disposing the
    // `using` block then popped nothing (stack.Count was already equal to the captured
    // depth), so every scoped property leaked into every subsequent log call on that async
    // flow — not just for the lifetime of the scope, but for the rest of the process on
    // that logical call chain.

    [Fact]
    public async Task BeginScope_PropertyIsVisibleWhileScopeIsOpen_AndGoneAfterDispose()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create().WriteTo(sink);
        var logger  = builder.BuildLogger("Cat");

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = "req-0007" }))
        {
            logger.Log(LogLevel.Information, "inside scope");
        }
        logger.Log(LogLevel.Information, "after scope");

        await Task.Delay(200, CancellationToken.None);

        captured.Should().HaveCount(2);
        captured[0].Properties.Should().ContainKey("CorrelationId");
        captured[0].Properties["CorrelationId"].Should().Be("req-0007");

        // The regression: this used to still contain "CorrelationId" because Dispose()
        // never popped it off the stack.
        captured[1].Properties.Should().NotContainKey("CorrelationId");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task BeginScope_NestedScopes_PopInLifoOrderAndLeaveNothingBehind()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create().WriteTo(sink);
        var logger  = builder.BuildLogger("Cat");

        using (logger.BeginScope(new Dictionary<string, object> { ["Outer"] = "outer-val" }))
        {
            logger.Log(LogLevel.Information, "outer only");
            using (logger.BeginScope(new Dictionary<string, object> { ["Inner"] = "inner-val" }))
            {
                logger.Log(LogLevel.Information, "outer and inner");
            }
            logger.Log(LogLevel.Information, "outer only again");
        }
        logger.Log(LogLevel.Information, "no scope");

        await Task.Delay(200, CancellationToken.None);

        captured.Should().HaveCount(4);

        captured[0].Properties.Should().ContainKey("Outer");
        captured[0].Properties.Should().NotContainKey("Inner");

        captured[1].Properties.Should().ContainKey("Outer");
        captured[1].Properties.Should().ContainKey("Inner");

        captured[2].Properties.Should().ContainKey("Outer");
        captured[2].Properties.Should().NotContainKey("Inner");

        captured[3].Properties.Should().NotContainKey("Outer");
        captured[3].Properties.Should().NotContainKey("Inner");

        await builder.GetQueue().DisposeAsync();
    }

    // ── Multiple sinks ─────────────────────────────────────────────────────────

    [Fact]
    public async Task MultipleSinks_AllReceiveEvents()
    {
        var captured1 = new List<LogEvent>();
        var captured2 = new List<LogEvent>();

        var builder = SinkSharpBuilder.Create()
            .WriteTo(new CaptureSink(captured1))
            .WriteTo(new CaptureSink(captured2));

        builder.BuildLogger("Cat").Log(LogLevel.Information, "msg");
        await Task.Delay(200, CancellationToken.None);

        captured1.Should().HaveCount(1);
        captured2.Should().HaveCount(1);

        await builder.GetQueue().DisposeAsync();
    }

    // ── Shutdown-cancellation safety for slow sinks (duplicate-delivery prevention) ─────────────
    //
    // Regression coverage for a bug where LogPipeline.ProcessAsync retried ANY sink whose
    // EmitAsync was cancelled during DrainAndStopAsync — including a sink whose operation had
    // already started and was genuinely in flight. For a sink whose underlying work cannot
    // actually be un-sent once started (a network client that already handed a request off to
    // its transport — e.g. a Kafka produce already queued with librdkafka), that retry delivers
    // the same event a second time: cancelling the LOCAL .NET await doesn't retract the remote
    // side effect. Found via a SinkSharp.Sinks.Kafka sample where calling DrainAndStopAsync()
    // while the very first produce was still stalled waiting on Kafka's idempotence-PID
    // negotiation caused that event to appear on the topic twice.
    //
    // The first fix for this made ProcessAsync never retry ANY sink cancelled mid-flight — which
    // in turn broke this project's own AsyncLogQueueTests durability tests, which rely on exactly
    // that retry to avoid losing events for an in-memory sink (DelayThenRecordSink) whose write
    // only commits strictly after its cancellable await, so retrying it is provably safe. Neither
    // "always retry" nor "never retry" is correct for every sink — it's sink-specific, which is
    // why ISink.SupportsSafeShutdownRetry exists: each sink declares its own answer, defaulting to
    // true (today's behavior, so DelayThenRecordSink and every other existing sink needs no
    // change) and overridden to false only by a sink like KafkaLogSink where it's genuinely
    // unsafe. The two tests below cover both sides of that distinction, using the same
    // deliberately-slow sink shape (a bounded delay, long enough to still be in flight when the
    // test cancels it) with only its declared opt-out differing.

    [Fact]
    public async Task ProcessAsync_SinkOptedOutAndGenuinelyInFlightWhenCancelled_IsNotRetried()
    {
        var slow         = new CountingSlowSink(supportsSafeShutdownRetry: false);
        var fastCaptured = new List<LogEvent>();

        var builder = SinkSharpBuilder.Create()
            .WriteTo(new CaptureSink(fastCaptured)) // second sink — forces the multi-sink fan-out branch
            .WriteTo(slow);
        var queue  = builder.GetQueue();
        var logger = builder.BuildLogger("Cat");

        logger.Log(LogLevel.Information, "msg");

        // Wait for the drainer to actually reach the slow sink's EmitAsync — i.e. the event is
        // genuinely in flight there, not merely still sitting unprocessed in the channel — before
        // triggering the cancellation this test is about.
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (Volatile.Read(ref slow.CallCount) == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(5, TestContext.Current.CancellationToken);
        slow.CallCount.Should().Be(1, "the slow sink should have started before we cancel it");

        await queue.DrainAndStopAsync(); // cancels the slow sink's in-flight await

        slow.CallCount.Should().Be(1,
            "a sink that opted out of SupportsSafeShutdownRetry must not be retried once its " +
            "own operation was genuinely in flight when cancelled");
    }

    [Fact]
    public async Task ProcessAsync_SinkDefaultOptInAndGenuinelyInFlightWhenCancelled_IsRetried()
    {
        var slow         = new CountingSlowSink(supportsSafeShutdownRetry: true); // the default
        var fastCaptured = new List<LogEvent>();

        var builder = SinkSharpBuilder.Create()
            .WriteTo(new CaptureSink(fastCaptured))
            .WriteTo(slow);
        var queue  = builder.GetQueue();
        var logger = builder.BuildLogger("Cat");

        logger.Log(LogLevel.Information, "msg");

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (Volatile.Read(ref slow.CallCount) == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(5, TestContext.Current.CancellationToken);
        slow.CallCount.Should().Be(1, "the slow sink should have started before we cancel it");

        await queue.DrainAndStopAsync(); // cancels the slow sink's in-flight await, then retries it

        slow.CallCount.Should().Be(2,
            "a sink that left SupportsSafeShutdownRetry at its true default must still be " +
            "retried once cancelled mid-flight — this is the existing durability guarantee " +
            "every other sink (including AsyncLogQueueTests' DelayThenRecordSink) relies on");
    }

    private sealed class CountingSlowSink(bool supportsSafeShutdownRetry) : ISink
    {
        public int CallCount;
        public string Name => "Slow";
        public bool SupportsSafeShutdownRetry => supportsSafeShutdownRetry;

        public async ValueTask EmitAsync(LogEvent e, CancellationToken ct)
        {
            Interlocked.Increment(ref CallCount);
            // A bounded (not infinite) delay: the FIRST call is awaited with the live,
            // cancellable token and is expected to be cut short by the test's cancellation —
            // simulating a sink whose operation is genuinely in flight (an awaited network
            // call), as opposed to one that checks for cancellation and bails out before doing
            // any real work. A RETRY, if one happens, is awaited with CancellationToken.None —
            // using an infinite delay there would hang the retry (and this test) forever, so
            // this completes on its own after a couple hundred milliseconds instead, keeping
            // the "retried" test fast while still proving the retry actually ran to completion.
            await Task.Delay(200, ct);
        }

        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            // Snapshot properties before ReturnToPool() clears them.
            // PooledLogEvent.ReturnToPool() calls Properties.Clear() on the same
            // Dictionary instance — capturing the reference would leave an empty dict.
            var snapshot = new LogEvent(e.Level, e.MessageTemplate,
                [], e.Exception, e.Category);
            foreach (var kv in e.Properties)
                snapshot.Properties[kv.Key] = kv.Value;
            captured.Add(snapshot);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
