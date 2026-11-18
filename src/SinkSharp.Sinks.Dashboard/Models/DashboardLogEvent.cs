using SinkSharp.Core;

namespace SinkSharp.Sinks.Dashboard.Models;

/// <summary>
/// A serialisable snapshot of a <see cref="LogEvent"/> sent to dashboard clients via SignalR.
/// </summary>
public sealed class DashboardLogEvent
{
    // LogEvent.EventId is a per-process counter, so "42" exists in every pod and again
    // after every restart. The dashboard keys rows, pins and history paging on Id, so it
    // is prefixed with a per-process token to stay unique across pods and restarts.
    private static readonly string InstanceId = Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Event ID, unique across pods and restarts: a per-process token followed by the
    /// sequential <see cref="LogEvent.EventId"/>, e.g. <c>3fa1c0de-42</c>.
    /// </summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>UTC timestamp in ISO-8601 format.</summary>
    public string Timestamp { get; init; } = string.Empty;

    /// <summary>Full log level name, e.g. <c>Information</c>.</summary>
    public string Level { get; init; } = string.Empty;

    /// <summary>Short log level for compact display, e.g. <c>INF</c>.</summary>
    public string LevelShort { get; init; } = string.Empty;

    /// <summary>Logger category name, e.g. <c>MyApp.OrderService</c>.</summary>
    public string Category { get; init; } = string.Empty;

    /// <summary>Last segment of the category for compact display.</summary>
    public string CategoryShort { get; init; } = string.Empty;

    /// <summary>Rendered log message with property values substituted.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Exception string, or <c>null</c> if none.</summary>
    public string? Exception { get; init; }

    /// <summary>Correlation ID from <see cref="Core.Enrichers.CorrelationContext"/>, or <c>null</c>.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Environment name, e.g. <c>Production</c>, or <c>null</c>.</summary>
    public string? Environment { get; init; }

    /// <summary>Structured properties extracted from the log event.</summary>
    public Dictionary<string, object?> Properties { get; init; } = [];

    /// <summary>Creates a <see cref="DashboardLogEvent"/> from a pipeline <see cref="LogEvent"/>.</summary>
    /// <param name="e">The log event to snapshot.</param>
    public static DashboardLogEvent From(LogEvent e) => new()
    {
        Id            = $"{InstanceId}-{e.EventId}",
        Timestamp     = e.Timestamp.ToString("O"),
        Level         = e.Level.ToString(),
        LevelShort    = e.Level switch {
            Microsoft.Extensions.Logging.LogLevel.Information => "INF",
            Microsoft.Extensions.Logging.LogLevel.Warning     => "WRN",
            Microsoft.Extensions.Logging.LogLevel.Error       => "ERR",
            Microsoft.Extensions.Logging.LogLevel.Critical    => "CRT",
            Microsoft.Extensions.Logging.LogLevel.Debug       => "DBG",
            Microsoft.Extensions.Logging.LogLevel.Trace       => "TRC",
            _                                                  => e.Level.ToString()[..3].ToUpperInvariant()
        },
        Category      = e.Category,
        CategoryShort = e.Category.Contains('.')
            ? e.Category[(e.Category.LastIndexOf('.') + 1)..]
            : e.Category,
        Message       = e.RenderedMessage,
        Exception     = e.Exception?.ToString(),
        CorrelationId = e.CorrelationId,
        Environment   = e.Environment,
        Properties    = new Dictionary<string, object?>(e.Properties),
    };
}

/// <summary>Queue and throughput statistics exposed by the dashboard REST endpoint.</summary>
public sealed class DashboardStats
{
    /// <summary>Total log events enqueued since startup.</summary>
    public long TotalEnqueued  { get; init; }

    /// <summary>Total log events fully processed through all sinks.</summary>
    public long TotalProcessed { get; init; }

    /// <summary>Total log events dropped due to queue overflow.</summary>
    public long TotalDropped   { get; init; }

    /// <summary>Events currently waiting in the queue to be processed.</summary>
    public int  PendingInQueue { get; init; }

    /// <summary>Error-level events in the recent buffer.</summary>
    public int  ErrorCount     { get; init; }

    /// <summary>Warning-level events in the recent buffer.</summary>
    public int  WarnCount      { get; init; }

    /// <summary>Information-level events in the recent buffer.</summary>
    public int  InfoCount      { get; init; }

    /// <summary>Maximum capacity of the recent event buffer (configured via bufferSize in WithDashboard).</summary>
    public int  BufferCapacity { get; init; }

    /// <summary>Seconds since the dashboard server started.</summary>
    public long UptimeSeconds  { get; init; }

    /// <summary>History store in use: <c>memory</c> (default) or e.g. <c>redis-streams</c>.</summary>
    public string HistoryStore { get; init; } = "memory";

    /// <summary><c>true</c> when history survives restarts and is shared across pods.</summary>
    public bool HistoryPersistent { get; init; }
}
