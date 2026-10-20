using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Queue;
using SinkSharp.Sinks.Dashboard.Hubs;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Sink that broadcasts log events to the real-time dashboard via SignalR.
/// Register via <see cref="DashboardExtensions.WithDashboard(SinkSharp.Core.SinkSharpBuilder, out DashboardSink, int)"/> and mount
/// via <see cref="DashboardMiddlewareExtensions.UseSinkSharpDashboard"/>.
/// </summary>
public sealed class DashboardSink : ISink
{
    private IHubContext<LogHub>? _hub;
    private AsyncLogQueue?       _queue;
    private readonly Stopwatch   _uptime = Stopwatch.StartNew();

    /// <inheritdoc/>
    public string Name => "Dashboard";

    /// <summary>In-memory ring buffer of recent events replayed to new SignalR connections.</summary>
    public LogBuffer Buffer { get; }

    /// <summary>Queue statistics exposed on the <c>/stats</c> endpoint. Set after BuildLogger().</summary>
    public AsyncLogQueue? QueueStats => _queue;

    /// <summary>Seconds since the sink was created.</summary>
    public long UptimeSeconds => (long)_uptime.Elapsed.TotalSeconds;

    /// <summary>Creates a <see cref="DashboardSink"/> backed by the given event buffer.</summary>
    /// <param name="buffer">Ring buffer holding recent log events for replay on connect.</param>
    public DashboardSink(LogBuffer buffer) => Buffer = buffer;

    internal void SetHubContext(IHubContext<LogHub> hub) => _hub = hub;
    internal void SetQueue(AsyncLogQueue queue)          => _queue = queue;
    internal void SetTokenStore(DashboardTokenStore ts)  => _tokens = ts;
    private DashboardTokenStore _tokens = new(null);

    /// <inheritdoc/>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var ev = DashboardLogEvent.From(logEvent);
        Buffer.Add(ev);
        if (_hub is not null)
            // Send only to the "logs" group — clients that passed a valid token
            // (or token auth is disabled). Unauthenticated connections are not in the group.
            await _hub.Clients.Group("logs").SendAsync("log", ev, ct);
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default)
        => ValueTask.CompletedTask;
}
