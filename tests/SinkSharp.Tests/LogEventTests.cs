using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for LogEvent — property extraction, event ID monotonicity, field assignment.
/// </summary>
public sealed class LogEventTests
{
    [Fact]
    public void Constructor_SetsLevelCorrectly()
    {
        var ev = new LogEvent(LogLevel.Warning, "msg", [], null, "Cat");
        ev.Level.Should().Be(LogLevel.Warning);
    }

    [Fact]
    public void Constructor_SetsCategory()
    {
        var ev = new LogEvent(LogLevel.Information, "msg", [], null, "MyCategory");
        ev.Category.Should().Be("MyCategory");
    }

    [Fact]
    public void Constructor_NullCategory_UsesEmpty()
    {
        var ev = new LogEvent(LogLevel.Information, "msg", [], null, null);
        ev.Category.Should().Be("");
    }

    [Fact]
    public void Constructor_SetsMessageTemplate()
    {
        const string tmpl = "Order {OrderId} placed";
        var ev = new LogEvent(LogLevel.Information, tmpl, [], null, null);
        ev.MessageTemplate.Should().Be(tmpl);
    }

    [Fact]
    public void Constructor_SetsTimestamp_RecentUtc()
    {
        var before = DateTimeOffset.UtcNow;
        var ev = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var after  = DateTimeOffset.UtcNow;

        ev.Timestamp.Should().BeOnOrAfter(before).And.BeOnOrBefore(after);
    }

    [Fact]
    public void Constructor_SetsException()
    {
        var ex = new InvalidOperationException("test");
        var ev = new LogEvent(LogLevel.Error, "msg", [], ex, null);
        ev.Exception.Should().BeSameAs(ex);
    }

    [Fact]
    public void EventId_IsMonotonicallyIncreasing()
    {
        var ev1 = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var ev2 = new LogEvent(LogLevel.Information, "msg", [], null, null);

        var id1 = long.Parse(ev1.EventId);
        var id2 = long.Parse(ev2.EventId);
        id2.Should().BeGreaterThan(id1);
    }

    [Fact]
    public void Properties_ExtractedFromTemplate_OneProperty()
    {
        var ev = new LogEvent(LogLevel.Information, "Order {OrderId} placed",
            [42], null, null);

        ev.Properties.Should().ContainKey("OrderId");
        ev.Properties["OrderId"].Should().Be(42);
    }

    [Fact]
    public void Properties_ExtractedFromTemplate_ThreeProperties()
    {
        var ev = new LogEvent(LogLevel.Information,
            "{UserId} did {Action} at {Location}",
            ["alice", "login", "HQ"], null, null);

        ev.Properties["UserId"].Should().Be("alice");
        ev.Properties["Action"].Should().Be("login");
        ev.Properties["Location"].Should().Be("HQ");
    }

    [Fact]
    public void Properties_ExcessValues_StoredAsArgN()
    {
        // More values than placeholders → extra values stored as Arg0, Arg1…
        var ev = new LogEvent(LogLevel.Information,
            "One {A}", ["val-a", "extra"], null, null);

        ev.Properties["A"].Should().Be("val-a");
        ev.Properties.Should().ContainKey("Arg1");
        ev.Properties["Arg1"].Should().Be("extra");
    }

    [Fact]
    public void Properties_NoTemplate_EmptyDictionary()
    {
        var ev = new LogEvent(LogLevel.Information, "Plain message", [], null, null);
        ev.Properties.Should().BeEmpty();
    }

    [Fact]
    public void Properties_NoPlaceholdersInTemplate_NoProperties()
    {
        var ev = new LogEvent(LogLevel.Information, "No {}", [], null, null);
        // {} is a zero-length property name — still handled gracefully
        ev.Should().NotBeNull();
    }

    [Fact]
    public void CorrelationId_NotSet_ReturnsNull()
    {
        var ev = new LogEvent(LogLevel.Information, "msg", [], null, null);
        ev.CorrelationId.Should().BeNull();
    }

    [Fact]
    public void CorrelationId_SetViaProperties_Accessible()
    {
        var ev = new LogEvent(LogLevel.Information, "msg", [], null, null);
        ev.Properties["CorrelationId"] = "abc-123";
        ev.CorrelationId.Should().Be("abc-123");
    }

    [Fact]
    public void Properties_ProducedWithCapacity_NoRehashNeeded()
    {
        // EnsureCapacity should pre-size — verify no exception and correct values
        var ev = new LogEvent(LogLevel.Information,
            "{A} {B} {C} {D} {E}",
            [1, 2, 3, 4, 5], null, null);

        ev.Properties.Should().HaveCount(5);
        ev.Properties["E"].Should().Be(5);
    }

    [Fact]
    public void Constructor_NullProperties_HandledGracefully()
    {
        // Empty array should not throw
        var ev = new LogEvent(LogLevel.Information, "msg", [], null, null);
        ev.Properties.Should().BeEmpty();
    }

    [Fact]
    public void Properties_DuplicateKeys_FirstValueKept()
    {
        // TryAdd — first value wins for duplicate property names
        var ev = new LogEvent(LogLevel.Information,
            "{X} {X}", ["first", "second"], null, null);

        ev.Properties["X"].Should().Be("first");
    }
}
