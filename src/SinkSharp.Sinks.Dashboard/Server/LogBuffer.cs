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
        while (_events.Count > _capacity)
            _events.TryDequeue(out _);

        switch (ev.Level)
        {
            case "Error":
            case "Critical":
                Interlocked.Increment(ref _errorCount); break;
            case "Warning":
                Interlocked.Increment(ref _warnCount); break;
            case "Information":
                Interlocked.Increment(ref _infoCount); break;
        }
    }

    /// <summary>Returns all events currently in the buffer, oldest first.</summary>
    public IEnumerable<DashboardLogEvent> GetAll() => _events.ToArray();
}
