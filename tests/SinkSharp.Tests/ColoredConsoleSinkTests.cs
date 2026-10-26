using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.Console;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for ColoredConsoleSink — verifies the sink emits without throwing,
/// returns synchronously, and honours the showFullCategory option.
/// Console output itself cannot be easily asserted in unit tests so we
/// focus on behaviour: no exceptions, correct Name, flush is a no-op.
/// </summary>
public sealed class ColoredConsoleSinkTests
{
    // ── Basic emit ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_DoesNotThrow_ForAllLevels()
    {
        var sink = new ColoredConsoleSink();
        var levels = new[]
        {
            LogLevel.Trace, LogLevel.Debug, LogLevel.Information,
            LogLevel.Warning, LogLevel.Error, LogLevel.Critical
        };

        foreach (var level in levels)
        {
            var ev  = MakeEvent(level, $"Test {level} message");
            var act = async () => await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
            await act.Should().NotThrowAsync($"level {level} must not throw");
        }
    }

    [Fact]
    public async Task EmitAsync_WithException_DoesNotThrow()
    {
        var sink = new ColoredConsoleSink();
        var ex   = new InvalidOperationException("test exception");
        var ev   = MakeEvent(LogLevel.Error, "Something failed", ex);

        var act = async () => await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task EmitAsync_WithProperties_DoesNotThrow()
    {
        var sink = new ColoredConsoleSink();
        var ev   = MakeEvent(LogLevel.Information, "Order {Id} placed by {User}");
        ev.Properties["Id"]   = 42;
        ev.Properties["User"] = "alice";

        var act = async () => await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task EmitAsync_EmptyCategory_DoesNotThrow()
    {
        var sink = new ColoredConsoleSink();
        var ev   = new LogEvent(LogLevel.Information, "msg", [], null, "");
        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task EmitAsync_LongCategory_DoesNotThrow()
    {
        var sink = new ColoredConsoleSink(showFullCategory: true);
        var ev   = new LogEvent(LogLevel.Information, "msg", [], null,
            "MyCompany.MyApp.Infrastructure.Messaging.Controllers.NotificationController");
        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
    }

    // ── Configuration ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmitAsync_ShowFullCategory_BothOptionsWork(bool showFull)
    {
        var sink = new ColoredConsoleSink(showFullCategory: showFull);
        var ev   = MakeEvent(LogLevel.Information, "msg");
        var act  = async () => await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await act.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmitAsync_ShowSourceContext_BothOptionsWork(bool showContext)
    {
        var sink = new ColoredConsoleSink(showSourceContext: showContext);
        var ev   = MakeEvent(LogLevel.Information, "msg");
        ev.Properties["CorrelationId"] = "abc-123";
        var act  = async () => await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await act.Should().NotThrowAsync();
    }

    // ── Name and flush ─────────────────────────────────────────────────────────

    [Fact]
    public void Name_IsConsole()
    {
        new ColoredConsoleSink().Name.Should().Be("Console");
    }

    [Fact]
    public async Task FlushAsync_IsNoOp_ReturnsImmediately()
    {
        var sink = new ColoredConsoleSink();
        var act  = async () => await sink.FlushAsync();
        await act.Should().NotThrowAsync();
    }

    // ── Concurrency ────────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_ConcurrentCalls_NoCrash()
    {
        var sink  = new ColoredConsoleSink();
        var tasks = Enumerable.Range(0, 20)
            .Select(i => sink.EmitAsync(MakeEvent(LogLevel.Information, $"msg {i}"), TestContext.Current.CancellationToken).AsTask());
        var act = async () => await Task.WhenAll(tasks);
        await act.Should().NotThrowAsync("concurrent writes are serialised by the internal lock");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static LogEvent MakeEvent(LogLevel level, string msg, Exception? ex = null)
        => new(level, msg, [], ex, "SinkSharp.Tests.MyService");
}
