using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for per-sink minimum level — #7 on the v1.1 roadmap.
/// WriteTo(sink, minLevel:) allows each sink to have its own level gate,
/// independent of the global minimum level.
/// </summary>
public sealed class PerSinkMinLevelTests
{
    // ── LogPipeline direct tests ───────────────────────────────────────────────

    [Fact]
    public async Task Pipeline_NoSinkLevels_AllSinksReceiveAllEvents()
    {
        // Arrange — no per-sink levels, original 4-arg constructor
        var captured = new List<LogEvent>();
        var sink = new CaptureSink(captured);
        var pipeline = new LogPipeline(
            LogLevel.Debug,
            [],
            [sink],
            new SinkSharp.Core.Pipeline.DefaultFormatter());

        // Act
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Debug,   "debug",   [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Warning,  "warning", [], null, null), TestContext.Current.CancellationToken);

        // Assert
        captured.Should().HaveCount(2);
    }

    [Fact]
    public async Task Pipeline_SinkLevelWarning_SkipsDebugAndInfo()
    {
        // Arrange
        var captured = new List<LogEvent>();
        var sink = new CaptureSink(captured);
        var pipeline = new LogPipeline(
            LogLevel.Debug,
            [],
            [sink],
            sinkLevels: [LogLevel.Warning],
            new SinkSharp.Core.Pipeline.DefaultFormatter());

        // Act
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Debug,       "debug",    [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Information,  "info",     [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Warning,      "warning",  [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Error,        "error",    [], null, null), TestContext.Current.CancellationToken);

        // Assert
        captured.Should().HaveCount(2, "Debug and Info are below Warning");
        captured.Select(e => e.Level).Should().Equal(LogLevel.Warning, LogLevel.Error);
    }

    [Fact]
    public async Task Pipeline_TwoSinks_IndependentLevels()
    {
        // Arrange
        // console: Debug+  |  file: Warning+
        var consoleLogs = new List<LogEvent>();
        var fileLogs    = new List<LogEvent>();
        var console     = new CaptureSink(consoleLogs);
        var file        = new CaptureSink(fileLogs);

        var pipeline = new LogPipeline(
            LogLevel.Debug,
            [],
            [console, file],
            sinkLevels: [LogLevel.Debug, LogLevel.Warning],
            new SinkSharp.Core.Pipeline.DefaultFormatter());

        // Act
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Debug,       "debug",   [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Information,  "info",    [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Warning,      "warning", [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Error,        "error",   [], null, null), TestContext.Current.CancellationToken);

        // Assert
        consoleLogs.Should().HaveCount(4, "console gets Debug+");
        fileLogs.Should().HaveCount(2,    "file gets Warning+ only");
        fileLogs.Select(e => e.Level).Should().Equal(LogLevel.Warning, LogLevel.Error);
    }

    [Fact]
    public async Task Pipeline_SinkLevelNone_ActsAsPassthrough()
    {
        // LogLevel.None (value 6) is the sentinel for "no per-sink guard".
        // The Passes() helper explicitly treats None as pass-through so that
        // WriteTo(sink) — which stores None — never silently blocks events.
        // Verify using the explicit sinkLevels overload with LogLevel.None.

        var captured = new List<LogEvent>();
        var sink = new CaptureSink(captured);
        var pipeline = new LogPipeline(
            LogLevel.Debug,
            [],
            [sink],
            sinkLevels: [LogLevel.None],  // explicit sentinel → pass-through
            new SinkSharp.Core.Pipeline.DefaultFormatter());

        await pipeline.ProcessAsync(new LogEvent(LogLevel.Debug,    "d", [], null, null), TestContext.Current.CancellationToken);
        await pipeline.ProcessAsync(new LogEvent(LogLevel.Critical,  "c", [], null, null), TestContext.Current.CancellationToken);

        captured.Should().HaveCount(2, "LogLevel.None is the pass-through sentinel");
    }

    // ── SinkSharpBuilder integration tests ────────────────────────────────────

    [Fact]
    public async Task Builder_WriteToWithMinLevel_SinkGetsOnlyMatchingEvents()
    {
        // Arrange
        var fileLogs = new List<LogEvent>();
        var builder  = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WriteTo(new CaptureSink(fileLogs), LogLevel.Warning);

        var logger = builder.BuildLogger("Test");

        // Act
        logger.Log(LogLevel.Debug,       "debug message");
        logger.Log(LogLevel.Information,  "info message");
        logger.Log(LogLevel.Warning,      "warning message");
        logger.Log(LogLevel.Error,        "error message");
        logger.Log(LogLevel.Critical,     "critical message");

        await Task.Delay(300, TestContext.Current.CancellationToken);

        // Assert
        fileLogs.Should().HaveCount(3, "only Warning/Error/Critical pass the per-sink guard");
        fileLogs.Select(e => e.Level)
                .Should().BeEquivalentTo(
                    new[] { LogLevel.Warning, LogLevel.Error, LogLevel.Critical },
                    "order not guaranteed across concurrent sink fan-out");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Builder_TwoSinks_EachWithOwnLevel()
    {
        // Classic real-world scenario: console=Debug, file=Warning
        var consoleLogs = new List<LogEvent>();
        var fileLogs    = new List<LogEvent>();

        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WriteTo(new CaptureSink(consoleLogs), LogLevel.Debug)
            .WriteTo(new CaptureSink(fileLogs),    LogLevel.Warning);

        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Debug,       "debug");
        logger.Log(LogLevel.Information,  "info");
        logger.Log(LogLevel.Warning,      "warning");
        logger.Log(LogLevel.Error,        "error");

        await Task.Delay(300, TestContext.Current.CancellationToken);

        consoleLogs.Should().HaveCount(4, "console receives Debug+");
        fileLogs.Should().HaveCount(2,    "file receives Warning+");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Builder_WriteTo_NoMinLevel_ActsAsPassthrough()
    {
        // WriteTo(sink) without minLevel — should not filter anything
        var captured = new List<LogEvent>();
        var builder  = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WriteTo(new CaptureSink(captured)); // no minLevel

        var logger = builder.BuildLogger("Test");
        logger.Log(LogLevel.Debug,    "debug");
        logger.Log(LogLevel.Warning,  "warning");

        await Task.Delay(300, TestContext.Current.CancellationToken);

        captured.Should().HaveCount(2, "WriteTo without minLevel never filters");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Builder_GlobalMinLevel_StillGatesBeforePerSinkLevel()
    {
        // Global min=Warning, per-sink min=Debug — events below Warning never reach the sink
        // because the enqueue guard fires first in SinkSharpLogger.
        var captured = new List<LogEvent>();
        var builder  = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Warning)
            .WriteTo(new CaptureSink(captured), LogLevel.Debug); // sink says Debug but global says Warning

        var logger = builder.BuildLogger("Test");
        logger.Log(LogLevel.Debug,       "debug — dropped by global");
        logger.Log(LogLevel.Information,  "info — dropped by global");
        logger.Log(LogLevel.Warning,      "warning — passes both");

        await Task.Delay(300, TestContext.Current.CancellationToken);

        captured.Should().HaveCount(1, "global level gates before per-sink level");
        captured[0].Level.Should().Be(LogLevel.Warning);

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Builder_ThreeSinks_MixedLevels_AllIndependent()
    {
        var logs1 = new List<LogEvent>(); // Debug+
        var logs2 = new List<LogEvent>(); // Error+
        var logs3 = new List<LogEvent>(); // no guard

        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WriteTo(new CaptureSink(logs1), LogLevel.Debug)
            .WriteTo(new CaptureSink(logs2), LogLevel.Error)
            .WriteTo(new CaptureSink(logs3));

        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Debug,    "d");
        logger.Log(LogLevel.Warning,  "w");
        logger.Log(LogLevel.Error,    "e");
        logger.Log(LogLevel.Critical, "c");

        await Task.Delay(300, TestContext.Current.CancellationToken);

        logs1.Should().HaveCount(4, "sink1: Debug+");
        logs2.Should().HaveCount(2, "sink2: Error+");
        logs3.Should().HaveCount(4, "sink3: no guard");

        await builder.GetQueue().DisposeAsync();
    }

    // ── Helper ────────────────────────────────────────────────────────────────

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            var snapshot = new LogEvent(e.Level, e.MessageTemplate, [], e.Exception, e.Category);
            foreach (var kv in e.Properties)
                snapshot.Properties[kv.Key] = kv.Value;
            captured.Add(snapshot);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
