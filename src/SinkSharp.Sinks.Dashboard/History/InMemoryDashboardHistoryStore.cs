using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard.History;

/// <summary>
/// Default history store: serves history straight from the in-process <see cref="LogBuffer"/>.
/// Nothing is kept across restarts and each pod sees only its own events.
/// </summary>
public sealed class InMemoryDashboardHistoryStore : IDashboardHistoryStore
{
    private readonly LogBuffer _buffer;

    /// <summary>Creates a store over the given ring buffer.</summary>
    public InMemoryDashboardHistoryStore(LogBuffer buffer) => _buffer = buffer;

    /// <inheritdoc/>
    public string Name => "memory";

    /// <inheritdoc/>
    public bool IsPersistent => false;

    /// <summary>No-op: <see cref="DashboardSink"/> has already added the event to the buffer.</summary>
    public void Append(DashboardLogEvent ev) { }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default) => ValueTask.CompletedTask;

    /// <inheritdoc/>
    public Task<DashboardHistoryPage> QueryAsync(DashboardHistoryQuery query, CancellationToken ct = default)
    {
        var snapshot = _buffer.GetAll();                                          // oldest first
        var all      = snapshot as DashboardLogEvent[] ?? snapshot.ToArray();
        var i   = all.Length - 1;

        if (!string.IsNullOrEmpty(query.Cursor))
        {
            // Resume just below the cursor event. If it has been evicted from the ring
            // buffer, everything older has been evicted too: nothing left to return.
            while (i >= 0 && all[i].Id != query.Cursor) i--;
            i--;
        }

        var matches = new List<DashboardLogEvent>(Math.Min(Math.Max(query.Count, 0), all.Length));
        var scanned = 0;
        string? cursor = query.Cursor;

        while (i >= 0 && matches.Count < query.Count && scanned < query.MaxScan)
        {
            var ev = all[i--];
            scanned++;
            cursor = ev.Id;
            if (query.Matches(ev)) matches.Add(ev);
        }

        return Task.FromResult(new DashboardHistoryPage
        {
            Events     = matches,
            Cursor     = cursor,
            HasMore    = i >= 0,
            Scanned    = scanned,
            Store      = Name,
            Persistent = false,
        });
    }
}
