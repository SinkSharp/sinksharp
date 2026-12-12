using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for PiiMaskingEnricher and the Mask() helper.
/// These are the most critical correctness tests — PII leaking to logs is a production risk.
/// </summary>
public sealed class PiiMaskingTests
{
    // ── Email ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("alice@example.com")]
    [InlineData("user.name+tag@domain.co.uk")]
    [InlineData("test123@sub.domain.org")]
    [InlineData("UPPER@CASE.COM")]
    public void Mask_Email_IsRedacted(string email)
    {
        var result = PiiMaskingEnricher.Mask(email);
        result.Should().Be("***@***.***");
        result.Should().NotContain("@example").And.NotContain(email.Split('@')[0]);
    }

    [Fact]
    public void Mask_EmailInSentence_OnlyEmailRedacted()
    {
        var result = PiiMaskingEnricher.Mask("User alice@example.com logged in");
        result.Should().Be("User ***@***.*** logged in");
    }

    [Fact]
    public void Mask_MultipleEmailsInString_AllRedacted()
    {
        var result = PiiMaskingEnricher.Mask("From alice@a.com to bob@b.com");
        result.Should().NotContain("alice").And.NotContain("bob");
        result.Should().Contain("***@***.***");
    }

    // ── Credit card ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("4111111111111111")]           // no separators
    [InlineData("4111-1111-1111-1111")]        // dashes
    [InlineData("4111 1111 1111 1111")]        // spaces
    public void Mask_CreditCard_IsRedacted(string card)
    {
        var result = PiiMaskingEnricher.Mask(card);
        result.Should().Be("****-****-****-****");
    }

    [Fact]
    public void Mask_CardInSentence_OnlyCardRedacted()
    {
        var result = PiiMaskingEnricher.Mask("Card: 4111-1111-1111-1111 charged");
        result.Should().Be("Card: ****-****-****-**** charged");
    }

    // ── SSN ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("123-45-6789")]
    [InlineData("000-00-0000")]
    public void Mask_Ssn_IsRedacted(string ssn)
    {
        var result = PiiMaskingEnricher.Mask(ssn);
        result.Should().Be("***-**-****");
    }

    // ── Phone ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("555-123-4567")]
    [InlineData("(555) 123-4567")]
    [InlineData("5551234567")]
    public void Mask_PhoneNumber_IsRedacted(string phone)
    {
        var result = PiiMaskingEnricher.Mask(phone);
        result.Should().Be("***-***-****");
    }

    // ── Mixed ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Mask_MultiplePatterns_AllRedacted()
    {
        var input  = "Email alice@test.com, card 4111-1111-1111-1111, ssn 123-45-6789";
        var result = PiiMaskingEnricher.Mask(input);

        result.Should().NotContain("alice");
        result.Should().NotContain("4111");
        result.Should().NotContain("123-45-6789");
        result.Should().Contain("***@***.***");
        result.Should().Contain("****-****-****-****");
        result.Should().Contain("***-**-****");
    }

    [Fact]
    public void Mask_NoPii_StringUnchanged()
    {
        const string input = "Order 42 placed successfully";
        PiiMaskingEnricher.Mask(input).Should().Be(input);
    }

    [Fact]
    public void Mask_EmptyString_ReturnsEmpty()
    {
        PiiMaskingEnricher.Mask("").Should().Be("");
    }

    // ── Enricher integration ───────────────────────────────────────────────────

    [Fact]
    public void Enrich_MasksStringPropertiesInPlace()
    {
        var enricher = new PiiMaskingEnricher();
        var ev       = new LogEvent(LogLevel.Information,
            "User {Email} logged in",
            ["alice@example.com"], null, null);
        var bag = new TestPropertyBag(ev);

        enricher.Enrich(ev, bag);

        ev.Properties["Email"].Should().Be("***@***.***");
    }

    [Fact]
    public void Enrich_NonStringProperties_NotModified()
    {
        var enricher = new PiiMaskingEnricher();
        var ev       = new LogEvent(LogLevel.Information,
            "Order {Id} amount {Amount}",
            [42, 99.99m], null, null);
        var bag = new TestPropertyBag(ev);

        enricher.Enrich(ev, bag);

        // Non-string values should not be altered
        ev.Properties["Id"].Should().Be(42);
        ev.Properties["Amount"].Should().Be(99.99m);
    }

    [Fact]
    public async Task Pipeline_MasksRenderedMessageAfterFormat()
    {
        // Verify the pipeline masks the rendered message too
        // (catches PII embedded as template literals, not properties)
        // RenderedMessage has internal set so we capture it inside the sink
        // before ReturnToPool() clears it, using a string list.
        var renderedMessages = new List<string>();
        var sink = new RenderedMessageCaptureSink(renderedMessages);
        var pipeline = new LogPipeline(
            LogLevel.Information,
            [new PiiMaskingEnricher()],
            [sink],
            new DefaultFormatter());

        var ev = new LogEvent(LogLevel.Information,
            "Contact alice@example.com for help",
            [], null, null);

        await pipeline.ProcessAsync(ev, CancellationToken.None);

        renderedMessages.Should().NotBeEmpty();
        renderedMessages[0].Should().NotContain("alice@example.com");
        renderedMessages[0].Should().Contain("***@***.***");
    }

    // ── False-positive guard ───────────────────────────────────────────────────

    [Fact]
    public void Mask_ShortNumbers_NotTreatedAsCard()
    {
        // 12 digits — not a card
        var result = PiiMaskingEnricher.Mask("Ref 123456789012");
        result.Should().Be("Ref 123456789012");
    }

    [Fact]
    public void Mask_VersionNumbers_NotMasked()
    {
        var result = PiiMaskingEnricher.Mask("Version 1.0.2 released");
        result.Should().Be("Version 1.0.2 released");
    }

    // ── GUID / trace-id false-positive guard ───────────────────────────────────
    // Regression tests for a real bug: the phone/credit-card/SSN patterns above
    // only guard against adjacent *digits*, not adjacent hex letters, and their
    // separators between digit groups are optional — so a GUID or raw hex
    // trace/span ID containing a run of ~10+ decimal digits was getting partially
    // overwritten by the phone pattern (e.g. "...9c22-1234567890b9" became
    // "...9c22-***-***-****b9").

    [Theory]
    [InlineData("user=5e4d455e-3a21-4f10-9c22-1234567890b9")]
    [InlineData("5e4d455e-3a21-4f10-9c22-1234567890b9")]
    [InlineData("a1b2c3d4-e5f6-4789-a012-3456789abcde")]
    public void Mask_Guid_NotMasked(string input)
    {
        PiiMaskingEnricher.Mask(input).Should().Be(input);
    }

    [Theory]
    [InlineData("trace.id: 4bf923571234567890cb11e4736a3ce9")]
    [InlineData("span.id: 1234567890ab")]
    [InlineData("span.id: 00f067aa0ba902b7")]
    public void Mask_HexTraceOrSpanId_NotMasked(string input)
    {
        PiiMaskingEnricher.Mask(input).Should().Be(input);
    }

    [Fact]
    public void Mask_GuidAndRealPii_OnlyPiiMasked()
    {
        var input  = "user=5e4d455e-3a21-4f10-9c22-1234567890b9 emailed alice@test.com";
        var result = PiiMaskingEnricher.Mask(input);

        result.Should().Contain("5e4d455e-3a21-4f10-9c22-1234567890b9", "the GUID must survive untouched");
        result.Should().Contain("***@***.***");
        result.Should().NotContain("alice@test.com");
    }

    [Fact]
    public void Enrich_TraceIdProperty_NotMasked()
    {
        // Mirrors how SinkSharpLogger populates logEvent.Properties["trace.id"]
        // from Activity.TraceId.ToString() (a 32-char lowercase hex string).
        var enricher = new PiiMaskingEnricher();
        var ev       = new LogEvent(LogLevel.Information, "request handled", [], null, null);
        var bag      = new TestPropertyBag(ev);
        ev.Properties["trace.id"] = "4bf923571234567890cb11e4736a3ce9";

        enricher.Enrich(ev, bag);

        ev.Properties["trace.id"].Should().Be("4bf923571234567890cb11e4736a3ce9");
    }

    private sealed class CaptureSink(List<LogEvent> captured) : ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            // Snapshot properties before ReturnToPool() clears them.
            // PooledLogEvent.ReturnToPool() calls Properties.Clear() on the same
            // Dictionary instance — capturing the reference would leave an empty dict.
            var snapshot = new LogEvent(e.Level, e.MessageTemplate,
                [], e.Exception, e.Category);
            foreach (var kv in e.Properties)
                snapshot.Properties[kv.Key] = kv.Value;
            captured.Add(snapshot);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    /// <summary>
    /// Captures RenderedMessage strings from events inside EmitAsync,
    /// before ReturnToPool() is called. RenderedMessage has internal set
    /// so we read the public getter and store the string value directly.
    /// </summary>
    private sealed class RenderedMessageCaptureSink(List<string> messages) : ISink
    {
        public string Name => "RenderedMessageCapture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            messages.Add(e.RenderedMessage);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
