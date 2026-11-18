using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Queue;
using SinkSharp.Sinks.Dashboard.History;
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
    internal void SetHistoryStore(IDashboardHistoryStore store) => _history = store;
    private IDashboardHistoryStore? _history;

    /// <summary>The history store events are forwarded to, or <c>null</c> before the dashboard is mounted.</summary>
    public IDashboardHistoryStore? HistoryStore => _history;
    private DashboardTokenStore _tokens = new(null);

    /// <summary>The token store configured by <c>UseSinkSharpDashboard</c> (open access until then).</summary>
    internal DashboardTokenStore TokenStore => _tokens;

    /// <inheritdoc/>
    public ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        if (IsOwnRequest(logEvent)) return ValueTask.CompletedTask;

        var ev = DashboardLogEvent.From(logEvent);
        Buffer.Add(ev);

        // Persistent history (e.g. Redis Streams). Append only queues the event — the
        // store writes in the background — so this never waits on the network. A store
        // failure must not stop the live stream below, hence the guard.
        try { _history?.Append(ev); }
        catch { /* history is best-effort */ }

        if (_hub is not null)
            BroadcastLive(_hub, ev);

        return ValueTask.CompletedTask;
    }

    // ── the dashboard's own traffic ───────────────────────────────────────────

    private string? _selfPath;

    // On from construction, not from mounting: SignalR logs while its services are being
    // created, which happens inside UseSinkSharpDashboard before the path could be set.
    private bool _hideOwnTraffic = true;

    /// <summary>
    /// Path the dashboard is mounted on; request logs below Warning for anything under it
    /// are left out of the dashboard. <c>null</c> shows everything.
    /// </summary>
    internal void SetSelfPath(string? pathPrefix)
    {
        _selfPath       = string.IsNullOrEmpty(pathPrefix) ? null : pathPrefix.TrimEnd('/');
        _hideOwnTraffic = _selfPath is not null;
    }

    // The dashboard's own transport: SignalR, its HTTP connection layer, WebSockets and the
    // Kestrel connections underneath. Below Warning these describe the plumbing that carries
    // the dashboard (every poll and every pushed event produces some), they carry no request
    // path to tell dashboard traffic from the app's, and at Trace level SignalR logs each
    // message it sends — which the dashboard would then send, and log, without end.
    private static readonly string[] PlumbingCategories =
    [
        "Microsoft.AspNetCore.SignalR",
        "Microsoft.AspNetCore.Http.Connections",
        "Microsoft.AspNetCore.WebSockets",
        "Microsoft.AspNetCore.Server.Kestrel",
    ];

    private bool IsOwnRequest(LogEvent e)
    {
        if (!_hideOwnTraffic || e.Level >= LogLevel.Warning) return false;

        if (e.Category is { } plumbing)
            foreach (var prefix in PlumbingCategories)
                if (plumbing.StartsWith(prefix, StringComparison.Ordinal)) return true;

        var self = _selfPath;
        if (self is null) return false;      // not mounted yet: no path to compare against

        // Request-path enrichment is on by default with UseSinkSharp(): trust it when present.
        if (e.Properties.TryGetValue("RequestPath", out var value) && value?.ToString() is { } path)
            return IsUnder(path, self);

        // No enrichment: fall back to ASP.NET Core's own request log lines, which carry the URL.
        return e.Category is { } category
            && category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
            && e.RenderedMessage is { } message
            && message.Contains(self, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnder(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (path.Length == prefix.Length || path[prefix.Length] == '/');

    // ── live broadcast ────────────────────────────────────────────────────────
    //
    // The send is NOT awaited. The pipeline waits for every sink before it takes the
    // next event, and with a Redis backplane this send is a network PUBLISH: when Redis
    // is unreachable it takes 5 seconds to time out. Awaiting it stalled the drainer —
    // and so every other sink — for 5 seconds per event (1.0.5 and earlier).
    //
    // Nothing is lost by not waiting: the event is already in the buffer and queued for
    // the history store, so a browser gets it on its next connect.

    private const int LiveSuspendMs = 5_000;    // pause sends this long after a failure
    private const int LiveLogEveryMs = 30_000;  // at most one stderr line per 30 s

    private long _liveSuspendedUntil;   // Environment.TickCount64; 0 = sending normally
    private long _liveLastLogTicks;
    private long _liveFailed;

    /// <summary>
    /// Live events that could not be delivered to connected dashboards (e.g. the Redis
    /// backplane was unreachable). They remain in the buffer and in history.
    /// </summary>
    public long LiveSendFailures => Interlocked.Read(ref _liveFailed);

    private void BroadcastLive(IHubContext<LogHub> hub, DashboardLogEvent ev)
    {
        // After a failure, skip sends for a few seconds rather than queueing thousands
        // of publishes that are each going to wait out the same timeout.
        if (Environment.TickCount64 < Interlocked.Read(ref _liveSuspendedUntil))
        {
            Interlocked.Increment(ref _liveFailed);
            return;
        }

        try
        {
            // Only the "logs" group: clients that passed a valid token (or token auth is
            // disabled). Unauthenticated connections are not in the group.
            var send = hub.Clients.Group("logs").SendAsync("log", ev);

            if (send.IsCompletedSuccessfully) return;      // in-process SignalR: the usual case

            _ = send.ContinueWith(
                static (t, state) => ((DashboardSink)state!).OnLiveSendFailed(t.Exception?.GetBaseException()),
                this, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            OnLiveSendFailed(ex);
        }
    }

    private void OnLiveSendFailed(Exception? ex)
    {
        Interlocked.Increment(ref _liveFailed);

        var now = Environment.TickCount64;
        Interlocked.Exchange(ref _liveSuspendedUntil, now + LiveSuspendMs);

        var last = Interlocked.Read(ref _liveLastLogTicks);
        if (last != 0 && now - last < LiveLogEveryMs) return;
        if (Interlocked.CompareExchange(ref _liveLastLogTicks, now, last) != last) return;

        var message = ex?.Message ?? "unknown error";
        if (message.Length > 160) message = message[..160] + "...";
        try
        {
            Console.Error.WriteLine(
                "[SinkSharp.Dashboard] Live stream to dashboards is failing " +
                $"({ex?.GetType().Name}: {message}). Logging continues; events stay in the " +
                "buffer and history and appear when a dashboard reconnects.");
        }
        catch { /* never throw from the pipeline */ }
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default)
        => _history?.FlushAsync(ct) ?? ValueTask.CompletedTask;
}
