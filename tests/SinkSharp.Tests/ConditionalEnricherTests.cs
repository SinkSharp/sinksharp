using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for conditional enrichment — #8.</summary>
public sealed class ConditionalEnricherTests
{
    [Fact]
    public async Task WithEnricher_When_OnlyRunsWhenPredicateTrue()
    {
        var captured = new List<LogEvent>();
        var builder  = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WithEnricher(new StampEnricher("Expensive", "yes"),
                when: e => e.Level >= LogLevel.Warning)
            .WriteTo(new CaptureSink(captured));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Information, "info — enricher should NOT run");
        logger.Log(LogLevel.Warning,     "warning — enricher SHOULD run");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        captured[0].Properties.Should().NotContainKey("Expensive");
        captured[1].Properties["Expensive"].Should().Be("yes");

        await builder.GetQueue().DisposeAsync();
    }

    [Fact]
    public async Task WithEnricher_NoGuard_AlwaysRuns()
    {
        var captured = new List<LogEvent>();
        var builder  = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Debug)
            .WithEnricher(new StampEnricher("Always", "true"))  // no when: predicate
            .WriteTo(new CaptureSink(captured));
        var logger = builder.BuildLogger("Test");

        logger.Log(LogLevel.Debug,   "debug");
        logger.Log(LogLevel.Warning, "warning");
        await Task.Delay(200, TestContext.Current.CancellationToken);

        captured.Should().HaveCount(2);
        captured[0].Properties["Always"].Should().Be("true");
        captured[1].Properties["Always"].Should().Be("true");

        await builder.GetQueue().DisposeAsync();
    }

    private sealed class StampEnricher(string key, string value) : IEnricher
    {
        public void Enrich(LogEvent e, IPropertyBag bag) => bag.AddOrUpdate(key, value);
    }

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            var s = new LogEvent(e.Level, e.MessageTemplate, [], e.Exception, e.Category);
            foreach (var kv in e.Properties) s.Properties[kv.Key] = kv.Value;
            captured.Add(s);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
