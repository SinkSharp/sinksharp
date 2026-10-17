using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for EnvironmentEnricher — stamps AppName, Environment, MachineName.</summary>
public sealed class EnvironmentEnricherTests
{
    [Fact]
    public void Enrich_AddsAppName()
    {
        var enricher = new EnvironmentEnricher("MyApp", "Production");
        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag = new TestPropertyBag(ev);

        enricher.Enrich(ev, bag);

        ev.Properties["AppName"].Should().Be("MyApp");
    }

    [Fact]
    public void Enrich_AddsEnvironment()
    {
        var enricher = new EnvironmentEnricher("App", "Staging");
        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag = new TestPropertyBag(ev);

        enricher.Enrich(ev, bag);

        ev.Properties["Environment"].Should().Be("Staging");
    }

    [Fact]
    public void Enrich_AddsMachineName()
    {
        var enricher = new EnvironmentEnricher("App", "Dev");
        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag = new TestPropertyBag(ev);

        enricher.Enrich(ev, bag);

        ev.Properties["MachineName"].Should().Be(Environment.MachineName);
    }

    [Fact]
    public void Enrich_MachineName_ReadOnceAtStartup()
    {
        // MachineName is captured in constructor — same value on every event
        var enricher = new EnvironmentEnricher("App", "Dev");
        var ev1 = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var ev2 = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag1 = new TestPropertyBag(ev1);
        var bag2 = new TestPropertyBag(ev2);

        enricher.Enrich(ev1, bag1);
        enricher.Enrich(ev2, bag2);

        ev1.Properties["MachineName"].Should().Be(ev2.Properties["MachineName"]);
    }

    [Fact]
    public void Enrich_OverwritesExistingProperty()
    {
        var enricher = new EnvironmentEnricher("NewApp", "NewEnv");
        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        ev.Properties["AppName"] = "OldApp";
        var bag = new TestPropertyBag(ev);

        enricher.Enrich(ev, bag);

        ev.Properties["AppName"].Should().Be("NewApp");
    }
}
