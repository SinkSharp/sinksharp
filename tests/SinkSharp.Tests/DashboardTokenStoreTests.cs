using FluentAssertions;
using SinkSharp.Sinks.Dashboard;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for DashboardTokenStore — the server-side token validation logic.
/// </summary>
public sealed class DashboardTokenStoreTests
{
    // ── IsEnabled ──────────────────────────────────────────────────────────────

    [Fact]
    public void IsEnabled_NullToken_False()
    {
        var store = new DashboardTokenStore(null);
        store.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public void IsEnabled_EmptyString_True()
    {
        // An empty string token means auth is configured but with empty secret
        // (edge case — developer misconfiguration, but should not crash)
        var store = new DashboardTokenStore("");
        store.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public void IsEnabled_ValidToken_True()
    {
        var store = new DashboardTokenStore("my-secret");
        store.IsEnabled.Should().BeTrue();
    }

    // ── IsValid — auth disabled ────────────────────────────────────────────────

    [Fact]
    public void IsValid_AuthDisabled_NullToken_True()
    {
        var store = new DashboardTokenStore(null);
        store.IsValid(null).Should().BeTrue("no auth configured — everyone allowed");
    }

    [Fact]
    public void IsValid_AuthDisabled_AnyToken_True()
    {
        var store = new DashboardTokenStore(null);
        store.IsValid("anything").Should().BeTrue("no auth configured — token ignored");
    }

    [Fact]
    public void IsValid_AuthDisabled_EmptyToken_True()
    {
        var store = new DashboardTokenStore(null);
        store.IsValid("").Should().BeTrue();
    }

    // ── IsValid — auth enabled ─────────────────────────────────────────────────

    [Fact]
    public void IsValid_AuthEnabled_CorrectToken_True()
    {
        var store = new DashboardTokenStore("secret-token");
        store.IsValid("secret-token").Should().BeTrue();
    }

    [Fact]
    public void IsValid_AuthEnabled_WrongToken_False()
    {
        var store = new DashboardTokenStore("secret-token");
        store.IsValid("wrong-token").Should().BeFalse();
    }

    [Fact]
    public void IsValid_AuthEnabled_NullToken_False()
    {
        var store = new DashboardTokenStore("secret-token");
        store.IsValid(null).Should().BeFalse("null token is not valid when auth is enabled");
    }

    [Fact]
    public void IsValid_AuthEnabled_EmptyToken_False()
    {
        var store = new DashboardTokenStore("secret-token");
        store.IsValid("").Should().BeFalse("empty token is not valid when auth is enabled");
    }

    [Fact]
    public void IsValid_AuthEnabled_CaseSensitive()
    {
        var store = new DashboardTokenStore("Secret-Token");
        store.IsValid("secret-token").Should().BeFalse("token comparison is case-sensitive");
        store.IsValid("SECRET-TOKEN").Should().BeFalse();
        store.IsValid("Secret-Token").Should().BeTrue();
    }

    [Fact]
    public void IsValid_AuthEnabled_WhitespaceDifference_False()
    {
        var store = new DashboardTokenStore("my-token");
        store.IsValid(" my-token").Should().BeFalse("leading space is not valid");
        store.IsValid("my-token ").Should().BeFalse("trailing space is not valid");
    }

    [Fact]
    public void Token_Property_ReturnsConfiguredToken()
    {
        const string token = "configured-secret";
        var store = new DashboardTokenStore(token);
        store.Token.Should().Be(token);
    }

    [Fact]
    public void Token_NullConfigured_ReturnsNull()
    {
        var store = new DashboardTokenStore(null);
        store.Token.Should().BeNull();
    }

    // ── Security edge cases ────────────────────────────────────────────────────

    [Fact]
    public void IsValid_VeryLongToken_HandledCorrectly()
    {
        var longToken = new string('x', 10_000);
        var store = new DashboardTokenStore(longToken);

        store.IsValid(longToken).Should().BeTrue();
        store.IsValid(longToken[..9999]).Should().BeFalse("shorter version is not valid");
    }

    [Fact]
    public void IsValid_SpecialCharacters_MatchExactly()
    {
        const string special = "tok€n-with-$peci@l-ch@rs!";
        var store = new DashboardTokenStore(special);

        store.IsValid(special).Should().BeTrue();
        store.IsValid("tok-n-with--peci-l-ch-rs!").Should().BeFalse();
    }
}
