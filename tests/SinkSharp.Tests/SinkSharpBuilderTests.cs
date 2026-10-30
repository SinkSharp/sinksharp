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

        await Task.Delay(200, TestContext.Current.CancellationToken);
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

        await Task.Delay(200, TestContext.Current.CancellationToken);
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
        await Task.Delay(200, TestContext.Current.CancellationToken);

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

        await Task.Delay(200, TestContext.Current.CancellationToken);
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
        await Task.Delay(200, TestContext.Current.CancellationToken);

        captured[0].Properties["Email"].Should().NotBe("alice@example.com");
        captured[0].Properties["Email"].Should().Be("***@***.***");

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
        await Task.Delay(200, TestContext.Current.CancellationToken);

        captured1.Should().HaveCount(1);
        captured2.Should().HaveCount(1);

        await builder.GetQueue().DisposeAsync();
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
