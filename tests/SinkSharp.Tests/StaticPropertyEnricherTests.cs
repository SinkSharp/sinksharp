using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for StaticPropertyEnricher — roadmap #9 (.WithProperty).</summary>
public sealed class StaticPropertyEnricherTests
{
    [Fact]
    public void Enrich_StampsConfiguredKeyAndValue()
    {
        var enricher = new StaticPropertyEnricher("Application", "Campaign.Api");
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties["Application"].Should().Be("Campaign.Api");
    }

    [Fact]
    public void Enrich_SameValueEachCall_CapturedOnceAtRegistration()
    {
        var enricher = new StaticPropertyEnricher("Region", "APAC");
        var e1 = new LogEvent(LogLevel.Information, "msg1", [], null, null);
        var e2 = new LogEvent(LogLevel.Information, "msg2", [], null, null);
        enricher.Enrich(e1, new TestPropertyBag(e1));
        enricher.Enrich(e2, new TestPropertyBag(e2));

        e1.Properties["Region"].Should().Be(e2.Properties["Region"]);
    }

    [Fact]
    public void Enrich_AllowsNullValue()
    {
        var enricher = new StaticPropertyEnricher("Optional", null);
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().ContainKey("Optional");
        logEvent.Properties["Optional"].Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Constructor_ThrowsOnNullOrEmptyKey(string? key)
    {
        var act = () => new StaticPropertyEnricher(key!, "value");
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task WithProperty_StampsAllEvents()
    {
        var captured = new List<LogEvent>();
        var sink     = new CaptureSink(captured);

        var builder = SinkSharpBuilder.Create()
            .WithProperty("Application", "Campaign.Api")
            .WithProperty("Region", "APAC")
            .WriteTo(sink);

        builder.BuildLogger("Cat").Log(LogLevel.Information, "msg");
        await Task.Delay(200, CancellationToken.None);

        captured[0].Properties["Application"].Should().Be("Campaign.Api");
        captured[0].Properties["Region"].Should().Be("APAC");

        await builder.GetQueue().DisposeAsync();
    }

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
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
