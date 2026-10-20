using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for MachineNameEnricher — #13.</summary>
public sealed class MachineNameEnricherTests
{
    [Fact]
    public void Enrich_StampsMachineName()
    {
        var enricher = new MachineNameEnricher();
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties["MachineName"].Should().Be(Environment.MachineName);
    }

    [Fact]
    public void Enrich_SameReferenceEachCall_NoCopy()
    {
        // MachineName is read once at startup and stored — same reference every call
        var enricher = new MachineNameEnricher();
        var e1 = new LogEvent(LogLevel.Information, "msg1", [], null, null);
        var e2 = new LogEvent(LogLevel.Information, "msg2", [], null, null);
        enricher.Enrich(e1, new TestPropertyBag(e1));
        enricher.Enrich(e2, new TestPropertyBag(e2));

        e1.Properties["MachineName"].Should().BeSameAs(e2.Properties["MachineName"]);
    }
}
