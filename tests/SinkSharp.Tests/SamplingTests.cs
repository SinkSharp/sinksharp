using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Sampling;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for pluggable sampling — v1.1.</summary>
public sealed class SamplingTests
{
    // ── PercentageSampler unit tests ────────────────────────────────────────

    [Fact]
    public void PercentageSampler_RateOne_AlwaysKeeps()
    {
        var s = new PercentageSampler(new SamplingOptions { [LogLevel.Debug] = 1.0 });
        for (var i = 0; i < 1000; i++)
            s.ShouldSample(LogLevel.Debug, "Test").Should().BeTrue();
    }

    [Fact]
    public void PercentageSampler_RateZero_AlwaysDrops()
    {
        var s = new PercentageSampler(new SamplingOptions { [LogLevel.Debug] = 0.0 });
        for (var i = 0; i < 1000; i++)
            s.ShouldSample(LogLevel.Debug, "Test").Should().BeFalse();
    }

    [Fact]
    public void PercentageSampler_Unlisted_DefaultsToKeep()
    {
        // Info not in options — should always keep
        var s = new PercentageSampler(new SamplingOptions { [LogLevel.Debug] = 0.0 });
        for (var i = 0; i < 100; i++)
            s.ShouldSample(LogLevel.Information, "Test").Should().BeTrue();
    }

    [Fact]
    public void PercentageSampler_Rate50_KeepsApproximatelyHalf()
    {
        var s    = new PercentageSampler(0.50, LogLevel.Debug);
        var kept = Enumerable.Range(0, 10_000)
            .Count(_ => s.ShouldSample(LogLevel.Debug, "Test"));
        // Statistical tolerance: 50% ± 3% with N=10,000
        kept.Should().BeInRange(4_700, 5_300,
            "rate=0.50 should keep approximately half at N=10,000");
    }

    [Fact]
    public void PercentageSampler_SimpleOverload_OnlyAffectsSpecifiedLevel()
    {
        var s = new PercentageSampler(0.0, maxLevel: LogLevel.Debug);
        s.ShouldSample(LogLevel.Debug,       "Test").Should().BeFalse("Debug: rate=0.0");
        s.ShouldSample(LogLevel.Information, "Test").Should().BeTrue("Info: above maxLevel, rate=1.0");
        s.ShouldSample(LogLevel.Warning,     "Test").Should().BeTrue("Warn: above maxLevel, rate=1.0");
    }

    [Fact]
    public void PercentageSampler_InvalidRate_Throws()
    {
        var act1 = () => new PercentageSampler(new SamplingOptions { [LogLevel.Debug] = 1.5 });
        act1.Should().Throw<ArgumentOutOfRangeException>("rate > 1.0 is invalid");

        var act2 = () => new PercentageSampler(new SamplingOptions { [LogLevel.Debug] = -0.1 });
        act2.Should().Throw<ArgumentOutOfRangeException>("rate < 0.0 is invalid");
    }

    // ── Integration: Warning/Error/Critical never sampled ───────────────────

    [Fact]
    public async Task Sampling_WarningAndAbove_NeverDropped()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WithSampling(rate: 0.0, maxLevel: LogLevel.Information)  // drop ALL Debug+Info
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Debug,       "debug — should be dropped");
        logger.Log(LogLevel.Information, "info — should be dropped");
        logger.Log(LogLevel.Warning,     "warning — must be kept");
        logger.Log(LogLevel.Error,       "error — must be kept");
        logger.Log(LogLevel.Critical,    "critical — must be kept");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(3, "Warning, Error, Critical must bypass sampling");
        logs.Select(l => l.Level).Should().BeEquivalentTo(
            [LogLevel.Warning, LogLevel.Error, LogLevel.Critical]);

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Sampling_RateOne_AllEventsPass()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WithSampling(rate: 1.0, maxLevel: LogLevel.Information)
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        for (var i = 0; i < 20; i++)
            logger.Log(LogLevel.Debug, "debug {I}", i);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(20, "rate=1.0 must keep everything");
        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Sampling_SamplingOptions_MultiLevel()
    {
        var logs    = new List<LogEvent>();
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WithSampling(new SamplingOptions
            {
                [LogLevel.Debug]       = 0.0,   // drop all Debug
                [LogLevel.Information] = 1.0,   // keep all Info
            })
            .WriteTo(new CaptureSink(logs));
        var logger = builder.BuildLogger("Test");

        for (var i = 0; i < 10; i++)
            logger.Log(LogLevel.Debug, "debug {I}", i);
        for (var i = 0; i < 10; i++)
            logger.Log(LogLevel.Information, "info {I}", i);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(10, "Debug dropped, Info kept");
        logs.Should().OnlyContain(l => l.Level == LogLevel.Information);
        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task Sampling_CustomSampler_Respected()
    {
        // Custom sampler: only keep events from category "MyApp"
        var logs    = new List<LogEvent>();
        var sampler = new CategorySampler("MyApp");
        var builder = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WithSampling(sampler)
            .WriteTo(new CaptureSink(logs));

        var loggerA = builder.BuildLogger("MyApp.Orders");
        var loggerB = builder.BuildLogger("ThirdParty.Lib");

        loggerA.Log(LogLevel.Debug, "from MyApp — kept");
        loggerB.Log(LogLevel.Debug, "from ThirdParty — dropped");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        logs.Should().HaveCount(1);
        logs[0].Category.Should().StartWith("MyApp");
        await builder.GetQueue().DisposeAsync();
    }

    // ── Test sink ────────────────────────────────────────────────────────────
    /// <summary>
    /// Captures emitted <see cref="LogEvent"/> instances for assertion.
    /// Snapshots properties on capture so pool recycle does not wipe them.
    /// </summary>
    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";

        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            // Snapshot via constructor — LogEvent properties are private set;
            // object initialiser syntax cannot be used from outside the assembly.
            var snapshot = new LogEvent(e.Level, e.MessageTemplate, [], e.Exception, e.Category);
            lock (captured) captured.Add(snapshot);
            return default;
        }

        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    // ── Custom sampler for test ──────────────────────────────────────────────
    private sealed class CategorySampler(string prefix) : ISampler
    {
        public bool ShouldSample(LogLevel level, string category)
            => category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
