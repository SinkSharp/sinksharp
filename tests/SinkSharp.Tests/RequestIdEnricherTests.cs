using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for RequestIdEnricher — #9 on the v1.1 roadmap.
/// Stamps HttpContext.TraceIdentifier as RequestId on every log event.
/// </summary>
public sealed class RequestIdEnricherTests
{
    [Fact]
    public void Enrich_WithActiveHttpContext_StampsRequestId()
    {
        var ctx = new DefaultHttpContext();
        ctx.TraceIdentifier = "0HN8L2I74S55P:00000001";

        var accessor = new FakeHttpContextAccessor(ctx);
        var enricher = new RequestIdEnricher(accessor);

        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag      = new TestPropertyBag(logEvent);

        enricher.Enrich(logEvent, bag);

        logEvent.Properties["RequestId"].Should().Be("0HN8L2I74S55P:00000001");
    }

    [Fact]
    public void Enrich_NoHttpContext_DoesNotAddProperty()
    {
        // Null context — background jobs, console apps, non-request code paths
        var accessor = new FakeHttpContextAccessor(null);
        var enricher = new RequestIdEnricher(accessor);

        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().NotContainKey("RequestId");
    }

    [Fact]
    public void Enrich_PopulatedTraceIdentifier_StampsRequestId()
    {
        // DefaultHttpContext auto-generates a TraceIdentifier — it cannot be set to null.
        // This test verifies the enricher correctly stamps whatever TraceIdentifier is present.
        var ctx = new DefaultHttpContext();
        // TraceIdentifier is auto-set by ASP.NET — just verify it gets stamped
        var accessor = new FakeHttpContextAccessor(ctx);
        var enricher = new RequestIdEnricher(accessor);

        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        // DefaultHttpContext always has a TraceIdentifier — verify it was stamped
        logEvent.Properties.Should().ContainKey("RequestId");
        logEvent.Properties["RequestId"].Should().Be(ctx.TraceIdentifier);
    }

    [Fact]
    public void Enrich_RequestIdAndCorrelationIdCoexist()
    {
        // Both can be set on the same event — they serve different purposes:
        // CorrelationId = business-level trace (propagated from upstream)
        // RequestId     = ASP.NET infrastructure trace (TraceIdentifier)
        var ctx = new DefaultHttpContext();
        ctx.TraceIdentifier = "INFRA-001";

        var accessor = new FakeHttpContextAccessor(ctx);
        var enricher = new RequestIdEnricher(accessor);

        var logEvent = new LogEvent(LogLevel.Information, "msg", [], null, null);
        logEvent.Properties["CorrelationId"] = "BIZ-CORR-001";

        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties["RequestId"].Should().Be("INFRA-001");
        logEvent.Properties["CorrelationId"].Should().Be("BIZ-CORR-001");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private sealed class FakeHttpContextAccessor(HttpContext? ctx) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => ctx; set { } }
    }
}
