using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SinkSharp.Sinks.Dashboard.Models;

namespace SinkSharp.Sinks.Dashboard.Server;

/// <summary>
/// Thread-safe ring buffer of recent <see cref="DashboardLogEvent"/> instances.
/// Replayed to new dashboard clients on connect so they see recent history immediately.
/// Older events are discarded when the buffer reaches capacity.
/// </summary>
public sealed class LogBuffer
{
    private readonly ConcurrentQueue<DashboardLogEvent> _events = new();
    private readonly int _capacity;
    private int _errorCount;
    private int _warnCount;
    private int _infoCount;

    /// <summary>Creates a <see cref="LogBuffer"/> with the specified maximum capacity.</summary>
    /// <param name="capacity">Maximum number of events to retain. Oldest are dropped when exceeded.</param>
    public LogBuffer(int capacity) => _capacity = capacity;

    /// <summary>Maximum number of events this buffer retains.</summary>
    public int Capacity => _capacity;

    /// <summary>Number of Error/Critical events in the buffer.</summary>
    public int ErrorCount => _errorCount;

    /// <summary>Number of Warning events in the buffer.</summary>
    public int WarnCount  => _warnCount;

    /// <summary>Number of Information events in the buffer.</summary>
    public int InfoCount  => _infoCount;

    /// <summary>
    /// Adds an event to the buffer, evicting the oldest if at capacity.
    /// Also increments the appropriate level counter.
    /// </summary>
    /// <param name="ev">The event to add.</param>
    public void Add(DashboardLogEvent ev)
    {
        _events.Enqueue(ev);
        IncrementCounter(ev.Level, +1);

        // When buffer is full, evict oldest and decrement its counter
        // so ErrorCount/WarnCount/InfoCount always reflect the CURRENT buffer,
        // not all-time totals. This ensures stats bar is correct after page refresh.
        while (_events.Count > _capacity)
        {
            if (_events.TryDequeue(out var evicted))
                IncrementCounter(evicted.Level, -1);
        }
    }

    private void IncrementCounter(string level, int delta)
    {
        switch (level)
        {
            case "Error":
            case "Critical": Interlocked.Add(ref _errorCount, delta); break;
            case "Warning":  Interlocked.Add(ref _warnCount,  delta); break;
            case "Information": Interlocked.Add(ref _infoCount, delta); break;
        }
    }

    /// <summary>Returns all events currently in the buffer, oldest first.</summary>
    public IEnumerable<DashboardLogEvent> GetAll() => _events.ToArray();
}
