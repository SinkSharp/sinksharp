using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>Tests for RequestPathEnricher — #14.</summary>
public sealed class RequestPathEnricherTests
{
    [Fact]
    public void Enrich_StampsHttpMethodAndPath()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path   = "/api/orders/42";

        var enricher = new RequestPathEnricher(new FakeHttpContextAccessor(ctx));
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties["HttpMethod"].Should().Be("GET");
        logEvent.Properties["RequestPath"].Should().Be("/api/orders/42");
    }

    [Fact]
    public void Enrich_NoHttpContext_NoPropertiesAdded()
    {
        var enricher = new RequestPathEnricher(new FakeHttpContextAccessor(null));
        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().NotContainKey("HttpMethod");
        logEvent.Properties.Should().NotContainKey("RequestPath");
    }

    private sealed class FakeHttpContextAccessor(HttpContext? ctx) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => ctx; set { } }
    }
}
