using Microsoft.AspNetCore.SignalR;
using SinkSharp.Sinks.Dashboard.History;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard.Hubs;

/// <summary>
/// SignalR hub that pushes log events to connected dashboard clients.
///
/// Auth mode behaviour:
///   none   — all connections join "logs" group and receive events.
///   token  — connection query string ?access_token= validated against
///            DashboardTokenStore. Valid → joins "logs". Invalid → silent,
///            connection stays open but receives nothing (CubeJS pattern).
///   bearer — ASP.NET JWT middleware has ALREADY validated the token before
///            OnConnectedAsync is reached (hub has RequireAuthorization applied).
///            So reaching here = valid → just join "logs" group.
/// </summary>
public sealed class LogHub : Hub
{
    // How long a connecting browser waits on the history store before falling back to
    // this process's buffer. Keeps the dashboard opening promptly when Redis is down.
    private static readonly TimeSpan ReplayTimeout = TimeSpan.FromSeconds(3);

    // With a Redis backplane, joining a group is a Redis SUBSCRIBE. Longer than the
    // 5 s Redis command timeout, so a genuine failure surfaces as an exception first.
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(8);

    private readonly LogBuffer              _buffer;
    private readonly DashboardTokenStore    _tokens;
    private readonly IDashboardHistoryStore _history;

    /// <summary>Creates a <see cref="LogHub"/> with the given buffer, token store and history store.</summary>
    /// <param name="buffer">In-process ring buffer of recent events.</param>
    /// <param name="tokens">Access-token store for token auth mode.</param>
    /// <param name="history">
    /// Where connect-time replay is read from. When not registered, the in-process
    /// buffer is used — the behaviour of every version before 1.1.0.
    /// </param>
    /// <param name="sink">
    /// The dashboard sink. Its token store is the one <c>UseSinkSharpDashboard(o =&gt; o.UseToken(...))</c>
    /// configured, and takes precedence over <paramref name="tokens"/>.
    /// </param>
    public LogHub(LogBuffer buffer, DashboardTokenStore tokens,
        IDashboardHistoryStore? history = null, DashboardSink? sink = null)
    {
        _buffer  = buffer;
        // Fix (1.1.0): the DI-registered token store is created before UseToken() runs and
        // has no token, so validating against it accepted every connection in token mode.
        // The sink carries the store that UseSinkSharpDashboard actually configured.
        _tokens  = sink?.TokenStore ?? tokens;
        _history = history ?? new InMemoryDashboardHistoryStore(buffer);
    }

    /// <summary>
    /// Validates the access token and joins valid clients to the "logs" group,
    /// replaying the recent buffer. Invalid tokens are silently ignored.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        // In bearer mode: RequireAuthorization on the hub endpoint means
        // ASP.NET rejects unauthenticated connections before reaching here.
        // So if we get here in bearer mode the JWT is already valid.
        //
        // In token mode: validate the simple secret from the query string.
        // In none mode: _tokens.IsValid(null) returns true (auth disabled).
        var token = Context.GetHttpContext()?.Request.Query["access_token"]
                           .FirstOrDefault();

        if (_tokens.IsValid(token))
        {
            // Start joining the live group first, so nothing emitted during the replay is
            // missed — but do not wait for it. With a Redis backplane the join needs Redis;
            // awaiting it here meant that with Redis down the browser got no replay at all,
            // even though the events were sitting in this process's buffer.
            Task join;
            try   { join = Groups.AddToGroupAsync(Context.ConnectionId, "logs"); }
            catch (Exception ex) { join = Task.FromException(ex); }

            await ReplayAsync();

            try
            {
                await join.WaitAsync(JoinTimeout, Context.ConnectionAborted);
            }
            catch (OperationCanceledException) when (Context.ConnectionAborted.IsCancellationRequested) { }
            catch
            {
                // Backplane unreachable: this browser has the replay but will not receive
                // new events until it reconnects. Tell it, rather than look live and stay silent.
                try { await Clients.Caller.SendAsync("live", new { available = false }, Context.ConnectionAborted); }
                catch { /* connection gone */ }
            }
        }
        // else: silent — connection open, no data. Page stays at "Waiting..."

        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Sends recent history to the connecting client (oldest first, as "log" messages),
    /// followed by one "history" message carrying the paging cursor for "Load older".
    /// </summary>
    private async Task ReplayAsync()
    {
        var ct = Context.ConnectionAborted;

        DashboardHistoryPage? page = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ReplayTimeout);

            page = await _history.QueryAsync(new DashboardHistoryQuery
            {
                Count   = _buffer.Capacity,
                MaxScan = _buffer.Capacity,
            }, timeout.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch
        {
            // Store unreachable (e.g. Redis down): fall back to this process's buffer
            // so the dashboard still opens with something useful.
        }

        if (page is null)
        {
            foreach (var ev in _buffer.GetAll())
                await Clients.Caller.SendAsync("log", ev, ct);

            await Clients.Caller.SendAsync("history", new
            {
                cursor     = (string?)null,
                hasMore    = false,
                store      = _history.Name,
                persistent = _history.IsPersistent,
                available  = false,
            }, ct);
            return;
        }

        for (var i = page.Events.Count - 1; i >= 0; i--)
            await Clients.Caller.SendAsync("log", page.Events[i], ct);

        if (_history.IsPersistent)
        {
            // A persistent store is written in the background, so this process's newest
            // events may not have reached it yet. Top up from the local buffer: anything
            // newer than the newest stored event that the page did not already contain.
            var seen   = new HashSet<string>(page.Events.Count);
            foreach (var ev in page.Events) seen.Add(ev.Id);
            var newest = page.Events.Count > 0 ? page.Events[0].Timestamp : string.Empty;

            foreach (var ev in _buffer.GetAll())
                if (!seen.Contains(ev.Id) && string.CompareOrdinal(ev.Timestamp, newest) > 0)
                    await Clients.Caller.SendAsync("log", ev, ct);
        }

        await Clients.Caller.SendAsync("history", new
        {
            cursor     = page.Cursor,
            hasMore    = page.HasMore,
            store      = _history.Name,
            persistent = _history.IsPersistent,
            available  = true,
        }, ct);
    }
}
