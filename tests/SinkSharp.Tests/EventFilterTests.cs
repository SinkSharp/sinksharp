using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for structured event filter — #12.</summary>
public sealed class EventFilterTests
{
    [Fact]
    public async Task Filter_DropsMatchingEvents()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .Filter(e => !e.MessageTemplate.Contains("health"))
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Information, "health check ping");
        logger.Log(LogLevel.Information, "order placed");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(1);
        logs[0].MessageTemplate.Should().Be("order placed");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Filter_MultipleFilters_AllMustPass()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .Filter(e => e.Level >= LogLevel.Warning)
            .Filter(e => !e.MessageTemplate.Contains("noise"))
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Information, "info — dropped by first filter");
        logger.Log(LogLevel.Warning,     "noise warning — dropped by second filter");
        logger.Log(LogLevel.Warning,     "real warning — passes both");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(1);
        logs[0].MessageTemplate.Should().Be("real warning — passes both");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Filter_NoFilters_AllEventsPass()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Debug,   "debug");
        logger.Log(LogLevel.Warning, "warning");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(2);

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Filter_DroppedEvents_NeverReachSink()
    {
        var sinkCallCount = 0;
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .Filter(e => false)  // drop everything
            .WriteTo(new CountingSink(() => sinkCallCount++));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Information, "msg1");
        logger.Log(LogLevel.Warning,     "msg2");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        sinkCallCount.Should().Be(0, "all events dropped before reaching sink");

        await builder.GetQueue().DisposeAsync();
    }

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            var s = new LogEvent(e.Level, e.MessageTemplate, [], e.Exception, e.Category);
            captured.Add(s);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class CountingSink(Action onEmit) : ISink
    {
        public string Name => "Counting";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        { onEmit(); return default; }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
