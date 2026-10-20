using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using System.Security.Claims;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for UserContextEnricher — #10 on the v1.1 roadmap.
/// Stamps authenticated user identity on every log event.
/// Must be safe for unauthenticated and anonymous endpoints.
/// </summary>
public sealed class UserContextEnricherTests
{
    // ── Authenticated user ─────────────────────────────────────────────────────

    [Fact]
    public void Enrich_AuthenticatedUser_StampsDefaultClaims()
    {
        var enricher = MakeEnricher(
            isAuthenticated: true,
            claims: [
                new Claim("sub",  "user-42"),
                new Claim("name", "Alice"),
                new Claim("role", "Admin"),
            ]);

        var logEvent = MakeEvent();
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties["UserId"].Should().Be("user-42");
        logEvent.Properties["UserName"].Should().Be("Alice");
        logEvent.Properties["UserRole"].Should().Be("Admin");
    }

    [Fact]
    public void Enrich_AuthenticatedUser_PartialClaims_OnlyPresentOnesStamped()
    {
        // User has sub and name but no role claim — common for service accounts
        var enricher = MakeEnricher(
            isAuthenticated: true,
            claims: [
                new Claim("sub",  "svc-account-7"),
                new Claim("name", "ServiceAccount"),
            ]);

        var logEvent = MakeEvent();
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties["UserId"].Should().Be("svc-account-7");
        logEvent.Properties["UserName"].Should().Be("ServiceAccount");
        logEvent.Properties.Should().NotContainKey("UserRole");
    }

    [Fact]
    public void Enrich_CustomClaimTypes_MappedCorrectly()
    {
        var enricher = MakeEnricher(
            isAuthenticated: true,
            claims: [new Claim("email", "alice@example.com")],
            claimTypes: ["email"]);

        var logEvent = MakeEvent();
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        // email has no default mapping → property name is the claim type itself
        logEvent.Properties["email"].Should().Be("alice@example.com");
    }

    // ── Unauthenticated / anonymous — must not throw, must not add properties ──

    [Fact]
    public void Enrich_UnauthenticatedRequest_NoPropertiesAdded()
    {
        // Anonymous endpoint — IsAuthenticated = false, no claims
        var enricher = MakeEnricher(isAuthenticated: false, claims: []);

        var logEvent = MakeEvent();
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        logEvent.Properties.Should().NotContainKey("UserId");
        logEvent.Properties.Should().NotContainKey("UserName");
        logEvent.Properties.Should().NotContainKey("UserRole");
    }

    [Fact]
    public void Enrich_NoHttpContext_NoException_NoPropertiesAdded()
    {
        // Background job, Worker Service, console app — no HTTP context at all
        var accessor = new FakeHttpContextAccessor(null);
        var enricher = new UserContextEnricher(accessor);

        var logEvent = MakeEvent();
        var act = () => enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        act.Should().NotThrow();
        logEvent.Properties.Should().BeEmpty();
    }

    [Fact]
    public void Enrich_NullIdentity_NoException_NoPropertiesAdded()
    {
        // HttpContext present but Identity is null (edge case in some middleware stacks)
        var ctx = new DefaultHttpContext();
        // DefaultHttpContext.User has a default ClaimsPrincipal with null Identity when not set
        ctx.User = new ClaimsPrincipal(); // no identity at all

        var accessor = new FakeHttpContextAccessor(ctx);
        var enricher = new UserContextEnricher(accessor);

        var logEvent = MakeEvent();
        var act = () => enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        act.Should().NotThrow();
        logEvent.Properties.Should().BeEmpty();
    }

    [Fact]
    public void Enrich_AuthenticatedUser_DoesNotOverwriteExistingProperties()
    {
        // If an earlier enricher already set UserId, UserContextEnricher respects it
        var enricher = MakeEnricher(
            isAuthenticated: true,
            claims: [new Claim("sub", "user-99")]);

        var logEvent = MakeEvent();
        logEvent.Properties["UserId"] = "already-set";
        enricher.Enrich(logEvent, new TestPropertyBag(logEvent));

        // TryAdd semantics — existing value is not overwritten
        logEvent.Properties["UserId"].Should().Be("already-set");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static LogEvent MakeEvent()
        => new(LogLevel.Information, "msg", [], null, null);

    private static UserContextEnricher MakeEnricher(
        bool isAuthenticated,
        Claim[] claims,
        string[]? claimTypes = null)
    {
        var identity  = new ClaimsIdentity(claims, isAuthenticated ? "Test" : null);
        var principal = new ClaimsPrincipal(identity);
        var ctx       = new DefaultHttpContext { User = principal };
        var accessor  = new FakeHttpContextAccessor(ctx);

        return claimTypes is null
            ? new UserContextEnricher(accessor)
            : new UserContextEnricher(accessor, claimTypes);
    }

    private sealed class FakeHttpContextAccessor(HttpContext? ctx) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => ctx; set { } }
    }
}
