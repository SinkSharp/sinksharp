using System.Diagnostics;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for ElapsedTimeEnricher — #15.</summary>
public sealed class ElapsedTimeEnricherTests
{
    [Fact]
    public void Enrich_WithStopwatch_StampsElapsedMs()
    {
        var sw  = Stopwatch.StartNew();
        var ctx = new DefaultHttpContext();
        ctx.Items[ElapsedTimeEnricher.StopwatchKey] = sw;

        var enricher = new ElapsedTimeEnricher(new FakeHttpContextAccessor(ctx));
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().ContainKey("ElapsedMs");
        ((long)logEvent.Properties["ElapsedMs"]!).Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void Enrich_NoHttpContext_NoPropertyAdded()
    {
        var enricher = new ElapsedTimeEnricher(new FakeHttpContextAccessor(null));
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().NotContainKey("ElapsedMs");
    }

    [Fact]
    public void Enrich_NoStopwatchInItems_NoPropertyAdded()
    {
        // Context exists but UseSinkSharp() middleware was not added — no stopwatch
        var ctx = new DefaultHttpContext(); // Items is empty
        var enricher = new ElapsedTimeEnricher(new FakeHttpContextAccessor(ctx));
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().NotContainKey("ElapsedMs");
    }

    [Fact]
    public async Task Enrich_ElapsedIncreases_WithTime()
    {
        var sw  = Stopwatch.StartNew();
        var ctx = new DefaultHttpContext();
        ctx.Items[ElapsedTimeEnricher.StopwatchKey] = sw;
        var accessor = new FakeHttpContextAccessor(ctx);
        var enricher = new ElapsedTimeEnricher(accessor);

        var e1 = new LogEvent(LogLevel.Information, "first", [], null, null);
        enricher.Enrich(e1, new TestPropertyBag(e1));
        var first = (long)e1.Properties["ElapsedMs"]!;

        await Task.Delay(50, TestContext.Current.CancellationToken);

        var e2 = new LogEvent(LogLevel.Information, "second", [], null, null);
        enricher.Enrich(e2, new TestPropertyBag(e2));
        var second = (long)e2.Properties["ElapsedMs"]!;

        second.Should().BeGreaterThan(first, "stopwatch keeps running between log calls");
    }

    private sealed class FakeHttpContextAccessor(HttpContext? ctx) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => ctx; set { } }
    }
}
