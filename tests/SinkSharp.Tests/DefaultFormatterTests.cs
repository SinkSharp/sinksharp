using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for DefaultFormatter — message template rendering.
/// </summary>
public sealed class DefaultFormatterTests
{
    private readonly DefaultFormatter _formatter = new();

    [Fact]
    public void Format_PlainText_ReturnedUnchanged()
    {
        var ev = MakeEvent("Plain message without placeholders", []);
        _formatter.Format(ev).Should().Be("Plain message without placeholders");
    }

    [Fact]
    public void Format_SingleProperty_SubstitutedCorrectly()
    {
        var ev = MakeEvent("Order {OrderId} placed", [42]);
        _formatter.Format(ev).Should().Be("Order 42 placed");
    }

    [Fact]
    public void Format_MultipleProperties_AllSubstituted()
    {
        var ev = MakeEvent("{User} did {Action}", ["alice", "login"]);
        _formatter.Format(ev).Should().Be("alice did login");
    }

    [Fact]
    public void Format_MissingProperty_KeepsPlaceholder()
    {
        // Property in template but not in event — keep {Name} in output
        var ev = new LogEvent(LogLevel.Information, "Hello {Name}", [], null, null);
        // No properties set
        _formatter.Format(ev).Should().Be("Hello {Name}");
    }

    [Fact]
    public void Format_NullPropertyValue_WritesNull()
    {
        var ev = MakeEvent("Value is {X}", [null]);
        _formatter.Format(ev).Should().Be("Value is null");
    }

    [Fact]
    public void Format_NoPlaceholders_FastPath()
    {
        // Should take the fast exit — no StringBuilder needed
        var ev = MakeEvent("Static message", []);
        var result = _formatter.Format(ev);
        result.Should().Be("Static message");
    }

    [Fact]
    public void Format_PropertyAtStart_RenderedCorrectly()
    {
        var ev = MakeEvent("{Level} occurred", ["Error"]);
        _formatter.Format(ev).Should().Be("Error occurred");
    }

    [Fact]
    public void Format_PropertyAtEnd_RenderedCorrectly()
    {
        var ev = MakeEvent("Level: {Level}", ["Warning"]);
        _formatter.Format(ev).Should().Be("Level: Warning");
    }

    [Fact]
    public void Format_IntegerProperty_RenderedAsString()
    {
        var ev = MakeEvent("Count: {Count}", [100]);
        _formatter.Format(ev).Should().Be("Count: 100");
    }

    [Fact]
    public void Format_DecimalProperty_RenderedAsString()
    {
        var ev = MakeEvent("Amount: {Amount}", [99.99m]);
        _formatter.Format(ev).Should().Be("Amount: 99.99");
    }

    [Fact]
    public void Format_EscapedBraces_NotTreatedAsProperty()
    {
        var ev = new LogEvent(LogLevel.Information,
            "Use {{literal}} braces", [], null, null);
        _formatter.Format(ev).Should().Be("Use {literal} braces");
    }

    [Fact]
    public void Format_AdjacentProperties_BothRendered()
    {
        var ev = MakeEvent("{A}{B}", ["hello", "world"]);
        _formatter.Format(ev).Should().Be("helloworld");
    }

    [Fact]
    public void Format_PropertyWithFormat_NameExtractedAndValueFound()
    {
        // {Amount:N2} — property name is "Amount", format spec stripped
        var ev = MakeEvent("Total {Amount:N2}", [42.5m]);
        // Value lookup uses "Amount" key — should find the property
        _formatter.Format(ev).Should().Contain("42.5");
    }

    [Fact]
    public void Format_LongTemplate_RenderedCorrectly()
    {
        var template = string.Join(" ", Enumerable.Range(0, 20).Select(i => $"{{P{i}}}"));
        var values   = Enumerable.Range(0, 20).Cast<object?>().ToArray();
        var ev       = MakeEvent(template, values);

        var result = _formatter.Format(ev);
        result.Should().Be(string.Join(" ", Enumerable.Range(0, 20)));
    }

    [Fact]
    public async Task Format_SetsRenderedMessageOnEvent_WhenCalledFromPipeline()
    {
        var ev = MakeEvent("Order {Id}", [99]);
        var pipeline = new LogPipeline(LogLevel.Information, [], [], _formatter);
        await pipeline.ProcessAsync(ev, TestContext.Current.CancellationToken);

        ev.RenderedMessage.Should().Be("Order 99");
    }

    private static LogEvent MakeEvent(string template, object?[] props) =>
        new(LogLevel.Information, template, props, null, "Test");
}
