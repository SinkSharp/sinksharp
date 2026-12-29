using FluentAssertions;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for LogBuffer — the dashboard's circular event store.
/// Counter accuracy after eviction was a real bug this suite caught before release.
/// </summary>
public sealed class LogBufferTests
{
    private static DashboardLogEvent MakeEvent(string level, string message = "test") =>
        new() { Level = level, Message = message, Timestamp = DateTime.UtcNow.ToString("O") };

    // ── Basic add ──────────────────────────────────────────────────────────────

    [Fact]
    public void Add_SingleEvent_StoredInBuffer()
    {
        var buf = new LogBuffer(500);
        buf.Add(MakeEvent("Information"));

        buf.GetAll().Should().HaveCount(1);
    }

    [Fact]
    public void Add_UpToCapacity_AllStored()
    {
        var buf = new LogBuffer(5);
        for (var i = 0; i < 5; i++) buf.Add(MakeEvent("Information"));

        buf.GetAll().Should().HaveCount(5);
    }

    // ── Eviction ───────────────────────────────────────────────────────────────

    [Fact]
    public void Add_BeyondCapacity_OldestEvicted()
    {
        var buf = new LogBuffer(3);
        buf.Add(MakeEvent("Information", "first"));
        buf.Add(MakeEvent("Information", "second"));
        buf.Add(MakeEvent("Information", "third"));
        buf.Add(MakeEvent("Information", "fourth")); // evicts "first"

        var events = buf.GetAll().ToList();
        events.Should().HaveCount(3);
        events.Should().NotContain(e => e.Message == "first");
        events.Should().Contain(e => e.Message == "fourth");
    }

    [Fact]
    public void Add_FarBeyondCapacity_CountNeverExceedsCapacity()
    {
        var buf = new LogBuffer(10);
        for (var i = 0; i < 100; i++) buf.Add(MakeEvent("Information"));

        buf.GetAll().Should().HaveCount(10);
    }

    // ── Counter accuracy ───────────────────────────────────────────────────────

    [Fact]
    public void ErrorCount_ReflectsCurrentBuffer_NotAllTime()
    {
        // Buffer capacity = 2, add 2 errors then 2 info events
        // The 2 errors should be evicted, ErrorCount should be 0
        var buf = new LogBuffer(2);
        buf.Add(MakeEvent("Error"));
        buf.Add(MakeEvent("Error"));
        buf.ErrorCount.Should().Be(2);

        // Now add info events — errors evicted
        buf.Add(MakeEvent("Information"));
        buf.Add(MakeEvent("Information"));

        buf.ErrorCount.Should().Be(0,
            "errors were evicted from the buffer — count must reflect current contents");
        buf.InfoCount.Should().Be(2);
    }

    [Fact]
    public void WarnCount_DecrementsOnEviction()
    {
        var buf = new LogBuffer(2);
        buf.Add(MakeEvent("Warning"));
        buf.Add(MakeEvent("Warning"));
        buf.WarnCount.Should().Be(2);

        buf.Add(MakeEvent("Information")); // evicts one Warning
        buf.WarnCount.Should().Be(1);

        buf.Add(MakeEvent("Information")); // evicts second Warning
        buf.WarnCount.Should().Be(0);
    }

    [Fact]
    public void InfoCount_IncrementsAndDecrements()
    {
        var buf = new LogBuffer(3);
        buf.Add(MakeEvent("Information"));
        buf.Add(MakeEvent("Information"));
        buf.InfoCount.Should().Be(2);

        buf.Add(MakeEvent("Information"));
        buf.Add(MakeEvent("Information")); // evicts first info
        buf.InfoCount.Should().Be(3);     // still 3 — capacity is 3
    }

    [Fact]
    public void CriticalEvents_CountedAsErrors()
    {
        var buf = new LogBuffer(10);
        buf.Add(MakeEvent("Critical"));

        buf.ErrorCount.Should().Be(1, "Critical counts as an error");
    }

    [Fact]
    public void CriticalEviction_DecrementsErrorCount()
    {
        var buf = new LogBuffer(1);
        buf.Add(MakeEvent("Critical"));
        buf.ErrorCount.Should().Be(1);

        buf.Add(MakeEvent("Information")); // evicts Critical
        buf.ErrorCount.Should().Be(0);
    }

    [Fact]
    public void AllCounters_ZeroOnEmpty()
    {
        var buf = new LogBuffer(100);
        buf.ErrorCount.Should().Be(0);
        buf.WarnCount.Should().Be(0);
        buf.InfoCount.Should().Be(0);
    }

    [Fact]
    public void GetAll_ReturnsOldestFirst()
    {
        var buf = new LogBuffer(3);
        buf.Add(MakeEvent("Information", "A"));
        buf.Add(MakeEvent("Information", "B"));
        buf.Add(MakeEvent("Information", "C"));

        var events = buf.GetAll().ToList();
        events[0].Message.Should().Be("A");
        events[2].Message.Should().Be("C");
    }

    // ── Mixed levels ───────────────────────────────────────────────────────────

    [Fact]
    public void MixedLevels_AllCountersAccurate()
    {
        var buf = new LogBuffer(10);
        buf.Add(MakeEvent("Error"));
        buf.Add(MakeEvent("Warning"));
        buf.Add(MakeEvent("Warning"));
        buf.Add(MakeEvent("Information"));

        buf.ErrorCount.Should().Be(1);
        buf.WarnCount.Should().Be(2);
        buf.InfoCount.Should().Be(1);
        buf.GetAll().Should().HaveCount(4);
    }

    [Fact]
    public void DebugEvents_NotCountedInAnyCounter()
    {
        var buf = new LogBuffer(10);
        buf.Add(MakeEvent("Debug"));

        buf.ErrorCount.Should().Be(0);
        buf.WarnCount.Should().Be(0);
        buf.InfoCount.Should().Be(0);
        buf.GetAll().Should().HaveCount(1, "event is stored but not counted");
    }

    // ── Thread safety ──────────────────────────────────────────────────────────

    [Fact]
    public void Add_ConcurrentAdds_NoDataRace()
    {
        var buf     = new LogBuffer(100);
        var threads = Enumerable.Range(0, 8)
            .Select(_ => new Thread(() =>
            {
                for (var i = 0; i < 50; i++)
                    buf.Add(MakeEvent("Information"));
            }))
            .ToList();

        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        // Should not throw and count should be capped at capacity
        buf.GetAll().Count().Should().BeLessThanOrEqualTo(100);
    }

    [Fact]
    public void Counters_ConcurrentMixedLevels_NeverNegative()
    {
        var buf     = new LogBuffer(10);
        var threads = Enumerable.Range(0, 4)
            .Select(i => new Thread(() =>
            {
                for (var j = 0; j < 20; j++)
                {
                    var level = (i + j) % 3 == 0 ? "Error"
                              : (i + j) % 3 == 1 ? "Warning"
                              : "Information";
                    buf.Add(MakeEvent(level));
                }
            }))
            .ToList();

        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        buf.ErrorCount.Should().BeGreaterThanOrEqualTo(0);
        buf.WarnCount.Should().BeGreaterThanOrEqualTo(0);
        buf.InfoCount.Should().BeGreaterThanOrEqualTo(0);
    }
}
