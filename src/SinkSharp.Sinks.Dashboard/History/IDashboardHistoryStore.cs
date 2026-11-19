using SinkSharp.Sinks.Dashboard.Models;

namespace SinkSharp.Sinks.Dashboard.History;

/// <summary>
/// Backing store for dashboard history: what a browser sees when it connects,
/// and what "Load older" pages through.
///
/// The default is <see cref="InMemoryDashboardHistoryStore"/> (the ring buffer, per process).
/// A persistent store, such as Redis Streams from the
/// <c>SinkSharp.Sinks.Dashboard.Redis</c> package, keeps history across restarts
/// and merges it across every pod writing to the same store.
/// </summary>
public interface IDashboardHistoryStore
{
    /// <summary>Short identifier shown in the dashboard, e.g. <c>memory</c> or <c>redis-streams</c>.</summary>
    string Name { get; }

    /// <summary><c>true</c> when history survives a process restart.</summary>
    bool IsPersistent { get; }

    /// <summary>
    /// Records an event. Called on the SinkSharp drainer thread for every event, so
    /// implementations must return immediately (queue and write in the background)
    /// and must never throw.
    /// </summary>
    void Append(DashboardLogEvent ev);

    /// <summary>Returns one page of history, newest first, older than <see cref="DashboardHistoryQuery.Cursor"/>.</summary>
    Task<DashboardHistoryPage> QueryAsync(DashboardHistoryQuery query, CancellationToken ct = default);

    /// <summary>Waits for queued events to reach the store. Called at shutdown.</summary>
    ValueTask FlushAsync(CancellationToken ct = default);

    /// <summary>
    /// Checks whether the store can currently be reached — independent of whether a
    /// dashboard happens to be open. Backs the <c>GET {dashboard}/health</c> endpoint and
    /// <see cref="SinkSharpDashboardHealthCheck"/> (ASP.NET Core health checks), so ops
    /// tooling can monitor the history store without a browser connected to notice.
    /// Must never throw and should apply its own short timeout internally — a caller's
    /// cancellation token is honoured but not relied on for that. The in-memory default
    /// is always reachable (there is nothing external to reach); <c>RedisStreamHistoryStore</c>
    /// overrides this with a real round-trip.
    /// </summary>
    Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);

    /// <summary>
    /// Events this store has written since the process started, or <c>null</c> if the
    /// store doesn't track this (the in-memory default never drops on write, so it has
    /// nothing to report). <c>RedisStreamHistoryStore</c> overrides this with a real counter.
    /// </summary>
    long? TotalWritten => null;

    /// <summary>
    /// Events this store has dropped — queue overflow or repeated write failure — since
    /// the process started, or <c>null</c> if the store doesn't track this. Surfaced on
    /// <c>/stats</c> and <c>/health</c> so a sustained Redis outage shows up as a rising
    /// number, not just a boolean.
    /// </summary>
    long? TotalDropped => null;
}

/// <summary>One page request against an <see cref="IDashboardHistoryStore"/>.</summary>
public sealed class DashboardHistoryQuery
{
    /// <summary>Opaque position from a previous page. <c>null</c> starts at the newest event.</summary>
    public string? Cursor { get; init; }

    /// <summary>Maximum number of matching events to return.</summary>
    public int Count { get; init; } = 200;

    /// <summary>
    /// Level filter. Short codes as used by the dashboard (<c>ERR</c> also matches Critical;
    /// <c>CRT</c>, <c>WRN</c>, <c>INF</c>, <c>DBG</c>, <c>TRC</c>) or a full level name such as <c>Warning</c>.
    /// </summary>
    public string? Level { get; init; }

    /// <summary>Case-insensitive text matched against message, category and correlation ID.</summary>
    public string? Text { get; init; }

    /// <summary>Exact correlation ID.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Only events at or after this time.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only events at or before this time.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>
    /// Maximum number of stored events examined for this page. Filters are applied by scanning,
    /// so this bounds the cost of one request; a page can come back short (or empty) with
    /// <see cref="DashboardHistoryPage.HasMore"/> still <c>true</c>.
    /// </summary>
    public int MaxScan { get; init; } = 5000;

    /// <summary><c>true</c> when <paramref name="ev"/> passes the level, text, correlation and time filters.</summary>
    public bool Matches(DashboardLogEvent ev)
    {
        if (!MatchesLevel(ev.Level, ev.LevelShort)) return false;

        if (!string.IsNullOrEmpty(CorrelationId) &&
            !string.Equals(ev.CorrelationId, CorrelationId, StringComparison.Ordinal))
            return false;

        if (!string.IsNullOrEmpty(Text))
        {
            const StringComparison ic = StringComparison.OrdinalIgnoreCase;
            var hit = (ev.Message?.Contains(Text, ic) ?? false)
                   || (ev.Category?.Contains(Text, ic) ?? false)
                   || (ev.CorrelationId?.Contains(Text, ic) ?? false);
            if (!hit) return false;
        }

        if (From is not null || To is not null)
        {
            if (!DateTimeOffset.TryParse(ev.Timestamp, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var ts))
                return false;
            if (From is not null && ts < From) return false;
            if (To   is not null && ts > To)   return false;
        }

        return true;
    }

    /// <summary>Level-only check, usable before an event has been deserialised.</summary>
    public bool MatchesLevel(string? level, string? levelShort)
    {
        if (string.IsNullOrEmpty(Level)) return true;
        const StringComparison ic = StringComparison.OrdinalIgnoreCase;

        // Dashboard semantics: the "ERR" filter shows Error and Critical together.
        if (Level.Equals("ERR", ic))
            return string.Equals(levelShort, "ERR", ic) || string.Equals(levelShort, "CRT", ic);

        return string.Equals(levelShort, Level, ic) || string.Equals(level, Level, ic);
    }
}

/// <summary>One page of history returned by an <see cref="IDashboardHistoryStore"/>.</summary>
public sealed class DashboardHistoryPage
{
    /// <summary>Matching events, newest first.</summary>
    public IReadOnlyList<DashboardLogEvent> Events { get; init; } = [];

    /// <summary>Pass as <see cref="DashboardHistoryQuery.Cursor"/> to continue with older events.</summary>
    public string? Cursor { get; init; }

    /// <summary><c>true</c> when older events may exist beyond <see cref="Cursor"/>.</summary>
    public bool HasMore { get; init; }

    /// <summary>How many stored events were examined to build this page.</summary>
    public int Scanned { get; init; }

    /// <summary>Name of the store that served the page.</summary>
    public string Store { get; init; } = string.Empty;

    /// <summary><c>true</c> when the store keeps history across restarts.</summary>
    public bool Persistent { get; init; }

    /// <summary>
    /// <c>false</c> when the store could not be reached and the page was served from this
    /// process's in-memory buffer instead.
    /// </summary>
    public bool Available { get; init; } = true;
}
