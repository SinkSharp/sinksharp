using FluentAssertions;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for MessageTemplateCache — the zero-allocation parse-and-cache layer.
/// </summary>
public sealed class MessageTemplateCacheTests
{
    [Fact]
    public void Parse_PlainText_ReturnsSingleTextToken()
    {
        var tokens = MessageTemplateCache.GetOrParse("Hello world");

        tokens.Should().HaveCount(1);
        tokens[0].IsProperty.Should().BeFalse();
        tokens[0].Value.Should().Be("Hello world");
    }

    [Fact]
    public void Parse_SingleProperty_ReturnsTwoTokens()
    {
        var tokens = MessageTemplateCache.GetOrParse("Order {OrderId} placed");

        tokens.Should().HaveCount(3);
        tokens[0].IsProperty.Should().BeFalse();
        tokens[0].Value.Should().Be("Order ");
        tokens[1].IsProperty.Should().BeTrue();
        tokens[1].Value.Should().Be("OrderId");
        tokens[2].IsProperty.Should().BeFalse();
        tokens[2].Value.Should().Be(" placed");
    }

    [Fact]
    public void Parse_MultipleProperties_AllExtracted()
    {
        var tokens = MessageTemplateCache.GetOrParse("User {UserId} logged in from {IpAddress}");

        var props = tokens.Where(t => t.IsProperty).ToArray();
        props.Should().HaveCount(2);
        props[0].Value.Should().Be("UserId");
        props[1].Value.Should().Be("IpAddress");
    }

    [Fact]
    public void Parse_PropertyWithFormat_StripsFormat()
    {
        // {Amount:N2} → property name should be "Amount" not "Amount:N2"
        var tokens = MessageTemplateCache.GetOrParse("Total {Amount:N2}");

        var prop = tokens.Single(t => t.IsProperty);
        prop.Value.Should().Be("Amount");
    }

    [Fact]
    public void Parse_PropertyWithAlignment_StripsAlignment()
    {
        // {Name,-10} → property name should be "Name"
        var tokens = MessageTemplateCache.GetOrParse("Name {Name,-10} end");

        var prop = tokens.Single(t => t.IsProperty);
        prop.Value.Should().Be("Name");
    }

    [Fact]
    public void Parse_EscapedBraces_ProducesLiteralBrace()
    {
        var tokens = MessageTemplateCache.GetOrParse("Value is {{literal}}");

        var text = string.Concat(tokens.Select(t => t.Value));
        text.Should().Be("Value is {literal}");
        tokens.Should().NotContain(t => t.IsProperty);
    }

    [Fact]
    public void Parse_EmptyTemplate_ReturnsNoTokens()
    {
        // Empty string has no text and no properties — parser returns empty array.
        // DefaultFormatter fast-exits for templates with no '{' and returns the template
        // as-is, so an empty template produces an empty rendered message correctly.
        var tokens = MessageTemplateCache.GetOrParse("");
        tokens.Should().BeEmpty("empty template has no text or property tokens to emit");
    }

    [Fact]
    public void Parse_TemplateWithNoProperties_ReturnsSingleToken()
    {
        var tokens = MessageTemplateCache.GetOrParse("No placeholders here");
        tokens.Should().HaveCount(1);
        tokens[0].IsProperty.Should().BeFalse();
    }

    [Fact]
    public void GetOrParse_SameTemplate_ReturnsSameArrayReference()
    {
        // Verifies caching — same string → same array object (reference equality)
        const string template = "Cache test {Id}";
        var first  = MessageTemplateCache.GetOrParse(template);
        var second = MessageTemplateCache.GetOrParse(template);

        object.ReferenceEquals(first, second).Should().BeTrue(
            "cached result should be the same array instance");
    }

    [Fact]
    public void Parse_UnclosedBrace_SkipsGracefully()
    {
        // Should not throw — malformed templates must be handled
        var act = () => MessageTemplateCache.GetOrParse("Unclosed {brace");
        act.Should().NotThrow();
    }

    [Fact]
    public void Parse_PropertyAtStart_ExtractedCorrectly()
    {
        var tokens = MessageTemplateCache.GetOrParse("{Level} message");

        tokens[0].IsProperty.Should().BeTrue();
        tokens[0].Value.Should().Be("Level");
        tokens[1].Value.Should().Be(" message");
    }

    [Fact]
    public void Parse_PropertyAtEnd_ExtractedCorrectly()
    {
        var tokens = MessageTemplateCache.GetOrParse("message {Level}");

        tokens.Last().IsProperty.Should().BeTrue();
        tokens.Last().Value.Should().Be("Level");
    }

    [Fact]
    public void Parse_AdjacentProperties_BothExtracted()
    {
        var tokens = MessageTemplateCache.GetOrParse("{A}{B}");

        var props = tokens.Where(t => t.IsProperty).ToArray();
        props.Should().HaveCount(2);
        props[0].Value.Should().Be("A");
        props[1].Value.Should().Be("B");
    }
}
