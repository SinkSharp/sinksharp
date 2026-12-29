using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Alerting;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using Xunit;

namespace SinkSharp.Tests;

public class AlertingSinkTests
{
    [Fact]
    public async Task EmitAsync_BelowThreshold_NoAlertDelivered()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule { Name = "errors", Threshold = 5, Window = TimeSpan.FromMinutes(5) },
        ]);

        for (var i = 0; i < 4; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);

        delivered.Should().BeEmpty("4 matching events is one short of the threshold of 5");
    }

    [Fact]
    public async Task EmitAsync_AtThreshold_FiresExactlyOneAlert()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule { Name = "errors", Threshold = 5, Window = TimeSpan.FromMinutes(5) },
        ]);

        for (var i = 0; i < 5; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);

        delivered.Should().ContainSingle("the 5th matching event crosses the threshold of 5, firing once");
        delivered[0].MessageTemplate.Should().Contain("errors").And.Contain("5");
    }

    [Fact]
    public async Task EmitAsync_DuringCooldown_DoesNotFireAgain()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule { Name = "errors", Threshold = 3, Window = TimeSpan.FromMinutes(5), Cooldown = TimeSpan.FromMinutes(15) },
        ]);

        for (var i = 0; i < 3; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);
        for (var i = 0; i < 10; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);

        delivered.Should().ContainSingle(
            "once fired, the rule enters cooldown and must not fire again for any of the next 10 matching events");
    }

    [Fact]
    public async Task EmitAsync_NonMatchingEvents_NeverCounted()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule { Name = "errors", Threshold = 3, Window = TimeSpan.FromMinutes(5) },
        ]);

        for (var i = 0; i < 20; i++)
            await sink.EmitAsync(InfoEvent(), TestContext.Current.CancellationToken);

        delivered.Should().BeEmpty("the default predicate only matches Error/Critical; Information events never count");
    }

    [Fact]
    public async Task EmitAsync_CustomPredicate_OnlyMatchingEventsCounted()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule
            {
                Name      = "db-timeouts",
                Predicate = e => e.Category == "Data",
                Threshold = 2,
                Window    = TimeSpan.FromMinutes(5),
            },
        ]);

        await sink.EmitAsync(new LogEvent(LogLevel.Error, "boom", [], null, "Web"), TestContext.Current.CancellationToken);
        await sink.EmitAsync(new LogEvent(LogLevel.Error, "timeout", [], null, "Data"), TestContext.Current.CancellationToken);
        delivered.Should().BeEmpty("only one Data-category event so far, one short of the threshold of 2");

        await sink.EmitAsync(new LogEvent(LogLevel.Error, "timeout again", [], null, "Data"), TestContext.Current.CancellationToken);
        delivered.Should().ContainSingle("the second Data-category event crosses the threshold of 2");
    }

    [Fact]
    public async Task EmitAsync_IndependentRules_EachTracksItsOwnWindowAndCooldown()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule { Name = "rule-a", Threshold = 2, Window = TimeSpan.FromMinutes(5) },
            new AlertRule { Name = "rule-b", Threshold = 4, Window = TimeSpan.FromMinutes(5) },
        ]);

        for (var i = 0; i < 2; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);

        delivered.Should().ContainSingle("rule-a's threshold of 2 is crossed; rule-b's threshold of 4 is not yet");
        delivered[0].MessageTemplate.Should().Contain("rule-a");

        for (var i = 0; i < 2; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);

        delivered.Should().HaveCount(2, "the same 4 events also cross rule-b's threshold of 4");
        delivered[1].MessageTemplate.Should().Contain("rule-b");
    }

    [Fact]
    public async Task EmitAsync_AfterFiring_WindowResetsRatherThanImmediatelyRefiring()
    {
        var delivered = new List<LogEvent>();
        var sink = new AlertingSink(new CaptureSink(delivered),
        [
            new AlertRule { Name = "errors", Threshold = 3, Window = TimeSpan.FromMinutes(5), Cooldown = TimeSpan.Zero },
        ]);

        for (var i = 0; i < 3; i++)
            await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);
        delivered.Should().ContainSingle();

        // Cooldown is zero, but the window was cleared on firing, so one more matching event
        // alone (1 of 3) must not immediately re-fire.
        await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);
        delivered.Should().ContainSingle(
            "firing clears the window, so a single subsequent event is only 1 of 3 toward the next alert");
    }

    [Fact]
    public void Constructor_NoRules_Throws()
    {
        var act = () => new AlertingSink(new CaptureSink([]), []);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SupportsSafeShutdownRetry_ForwardsDeliverySinkValue()
    {
        var falseSink = new AlertingSink(new FixedRetrySink(false),
            [new AlertRule { Name = "r", Threshold = 1 }]);
        var trueSink = new AlertingSink(new FixedRetrySink(true),
            [new AlertRule { Name = "r", Threshold = 1 }]);

        falseSink.SupportsSafeShutdownRetry.Should().BeFalse();
        trueSink.SupportsSafeShutdownRetry.Should().BeTrue();
    }

    private static LogEvent ErrorEvent() => new(LogLevel.Error, "something failed", [], null, "Test");
    private static LogEvent InfoEvent()  => new(LogLevel.Information, "all fine", [], null, "Test");

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            captured.Add(e);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class FixedRetrySink(bool supportsSafeShutdownRetry) : ISink
    {
        public string Name => "Fixed";
        public bool SupportsSafeShutdownRetry => supportsSafeShutdownRetry;
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default) => default;
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
