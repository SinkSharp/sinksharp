using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.Dashboard.History;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for dashboard history (v1.1.0): the paging/filter contract every
/// <see cref="IDashboardHistoryStore"/> must honour, exercised on the default in-memory store.
/// The Redis Streams store implements the same contract and needs a Redis server to test.
/// </summary>
public sealed class DashboardHistoryTests
{
    private static DashboardLogEvent Ev(int n, string levelShort = "INF", string? corr = null) => new()
    {
        Id            = $"t-{n}",
        Timestamp     = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero).AddSeconds(n).ToString("O"),
        Level         = levelShort switch { "ERR" => "Error", "CRT" => "Critical", "WRN" => "Warning", "DBG" => "Debug", _ => "Information" },
        LevelShort    = levelShort,
        Category      = "Shop.OrderService",
        Message       = $"Order {n} placed",
        CorrelationId = corr ?? $"corr-{n % 5}",
    };

    private static (LogBuffer Buffer, InMemoryDashboardHistoryStore Store) Seed(int count, int capacity = 500)
    {
        var buffer = new LogBuffer(capacity);
        for (var i = 1; i <= count; i++)
            buffer.Add(Ev(i, i % 20 == 0 ? "ERR" : i % 50 == 25 ? "CRT" : i % 10 == 0 ? "WRN" : "INF"));
        return (buffer, new InMemoryDashboardHistoryStore(buffer));
    }

    // ── Paging ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Query_NoCursor_ReturnsNewestFirst()
    {
        var (_, store) = Seed(100);

        var page = await store.QueryAsync(new DashboardHistoryQuery { Count = 10 }, CancellationToken.None);

        page.Events.Select(e => e.Id).Should().Equal(Enumerable.Range(91, 10).Reverse().Select(n => $"t-{n}"));
        page.HasMore.Should().BeTrue();
        page.Cursor.Should().Be("t-91");
        page.Store.Should().Be("memory");
        page.Persistent.Should().BeFalse();
    }

    [Fact]
    public async Task Query_FollowingCursor_CoversEverythingOnceWithoutOverlap()
    {
        var (_, store) = Seed(95);
        var seen = new List<string>();
        string? cursor = null;
        DashboardHistoryPage page;

        do
        {
            page = await store.QueryAsync(new DashboardHistoryQuery { Count = 20, Cursor = cursor }, CancellationToken.None);
            seen.AddRange(page.Events.Select(e => e.Id));
            cursor = page.Cursor;
        }
        while (page.HasMore);

        seen.Should().HaveCount(95).And.OnlyHaveUniqueItems();
        seen.First().Should().Be("t-95");
        seen.Last().Should().Be("t-1");
    }

    [Fact]
    public async Task Query_WholeBufferInOnePage_HasNoMore()
    {
        var (buffer, store) = Seed(40);

        var page = await store.QueryAsync(
            new DashboardHistoryQuery { Count = buffer.Capacity, MaxScan = buffer.Capacity }, CancellationToken.None);

        page.Events.Should().HaveCount(40);
        page.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task Query_CursorEvictedFromBuffer_ReturnsNothingAndNoMore()
    {
        var (_, store) = Seed(30);

        var page = await store.QueryAsync(new DashboardHistoryQuery { Cursor = "no-longer-in-buffer" }, CancellationToken.None);

        page.Events.Should().BeEmpty();
        page.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task Query_EmptyBuffer_ReturnsEmptyPage()
    {
        var store = new InMemoryDashboardHistoryStore(new LogBuffer(10));

        var page = await store.QueryAsync(new DashboardHistoryQuery(), CancellationToken.None);

        page.Events.Should().BeEmpty();
        page.HasMore.Should().BeFalse();
        page.Cursor.Should().BeNull();
    }

    // ── Filters ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Query_LevelErr_MatchesErrorAndCritical()
    {
        var (_, store) = Seed(100);

        var page = await store.QueryAsync(new DashboardHistoryQuery { Count = 100, Level = "ERR" }, CancellationToken.None);

        page.Events.Should().OnlyContain(e => e.LevelShort == "ERR" || e.LevelShort == "CRT");
        page.Events.Should().HaveCount(5 + 2);   // 20,40,60,80,100 + 25,75
    }

    [Theory]
    [InlineData("WRN")]
    [InlineData("wrn")]
    [InlineData("Warning")]
    public async Task Query_Level_AcceptsShortCodeOrFullName(string level)
    {
        var (_, store) = Seed(100);

        var page = await store.QueryAsync(new DashboardHistoryQuery { Count = 100, Level = level }, CancellationToken.None);

        page.Events.Should().HaveCount(5).And.OnlyContain(e => e.Level == "Warning");   // 10,30,50,70,90
    }

    [Fact]
    public async Task Query_Text_IsCaseInsensitiveAcrossMessageCategoryAndCorrelation()
    {
        var (_, store) = Seed(100);

        (await store.QueryAsync(new DashboardHistoryQuery { Text = "ORDER 42 " }, CancellationToken.None))
            .Events.Should().ContainSingle().Which.Id.Should().Be("t-42");
        (await store.QueryAsync(new DashboardHistoryQuery { Count = 500, Text = "orderservice" }, CancellationToken.None))
            .Events.Should().HaveCount(100);
        (await store.QueryAsync(new DashboardHistoryQuery { Count = 500, Text = "CORR-3" }, CancellationToken.None))
            .Events.Should().HaveCount(20);
    }

    [Fact]
    public async Task Query_CorrelationId_IsExactMatch()
    {
        var buffer = new LogBuffer(10);
        buffer.Add(Ev(1, corr: "abc"));
        buffer.Add(Ev(2, corr: "abcd"));
        var store = new InMemoryDashboardHistoryStore(buffer);

        var page = await store.QueryAsync(new DashboardHistoryQuery { CorrelationId = "abc" }, CancellationToken.None);

        page.Events.Should().ContainSingle().Which.Id.Should().Be("t-1");
    }

    [Fact]
    public async Task Query_FromTo_BoundsByEventTimestamp()
    {
        var (_, store) = Seed(100);
        var t0 = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);

        var page = await store.QueryAsync(new DashboardHistoryQuery
        {
            Count = 500, From = t0.AddSeconds(11), To = t0.AddSeconds(20),
        }, CancellationToken.None);

        page.Events.Select(e => e.Id).Should().Equal(Enumerable.Range(11, 10).Reverse().Select(n => $"t-{n}"));
    }

    [Fact]
    public async Task Query_MaxScan_StopsEarlyAndReportsMore()
    {
        var (_, store) = Seed(100);

        var page = await store.QueryAsync(
            new DashboardHistoryQuery { Count = 50, Level = "DBG", MaxScan = 30 }, CancellationToken.None);

        page.Events.Should().BeEmpty();
        page.Scanned.Should().Be(30);
        page.HasMore.Should().BeTrue();     // caller continues from page.Cursor
        page.Cursor.Should().Be("t-71");
    }

    // ── Store contract ─────────────────────────────────────────────────────────

    [Fact]
    public void InMemoryStore_IsNotPersistent_AndAppendIsANoOp()
    {
        var buffer = new LogBuffer(10);
        var store  = new InMemoryDashboardHistoryStore(buffer);

        store.Append(Ev(1));     // DashboardSink adds to the buffer itself; the store must not add again

        store.Name.Should().Be("memory");
        store.IsPersistent.Should().BeFalse();
        buffer.GetAll().Should().BeEmpty();
    }

    // ── Event identity ─────────────────────────────────────────────────────────

    [Fact]
    public void From_Id_IsInstancePrefixPlusEventId_SoPodsCannotCollide()
    {
        var a = new LogEvent(LogLevel.Information, "one", [], null, "Cat");
        var b = new LogEvent(LogLevel.Information, "two", [], null, "Cat");

        var da = DashboardLogEvent.From(a);
        var db = DashboardLogEvent.From(b);

        da.Id.Should().EndWith($"-{a.EventId}");
        da.Id.Should().NotBe(a.EventId);
        da.Id.Should().NotBe(db.Id);
        da.Id[..da.Id.LastIndexOf('-')].Should().Be(db.Id[..db.Id.LastIndexOf('-')], "one process uses one instance prefix");
    }
}
