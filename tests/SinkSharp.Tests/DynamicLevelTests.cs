using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for dynamic minimum level at runtime — #11.</summary>
public sealed class DynamicLevelTests : IDisposable
{
    public DynamicLevelTests()
        => SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None); // reset before each test

    public void Dispose()
        => SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None); // reset after each test

    [Fact]
    public async Task SetGlobalLevel_Debug_AllowsDebugEvents()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Warning)      // startup level = Warning
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.Debug); // override at runtime

        logger.Log(LogLevel.Debug, "debug message");
        logger.Log(LogLevel.Warning, "warning message");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(2, "runtime override allows Debug even though startup was Warning");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task SetGlobalLevel_None_RestoresStartupLevel()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Warning)
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.Debug);
        SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None); // restore

        logger.Log(LogLevel.Debug, "should be dropped");
        logger.Log(LogLevel.Warning, "should pass");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(1);
        logs[0].Level.Should().Be(LogLevel.Warning);

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public void GetGlobalLevel_ReturnsCurrentLevel()
    {
        SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.Debug);
        SinkSharpLoggerFactory.GetGlobalLevel().Should().Be(LogLevel.Debug);
        SinkSharpLoggerFactory.SetGlobalLevel(LogLevel.None);
        SinkSharpLoggerFactory.GetGlobalLevel().Should().Be(LogLevel.None);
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
}
