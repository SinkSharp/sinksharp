using Microsoft.AspNetCore.SignalR;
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
    private readonly LogBuffer           _buffer;
    private readonly DashboardTokenStore _tokens;

    /// <summary>Creates a <see cref="LogHub"/> with the given buffer and token store.</summary>
    public LogHub(LogBuffer buffer, DashboardTokenStore tokens)
    {
        _buffer = buffer;
        _tokens = tokens;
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
            await Groups.AddToGroupAsync(Context.ConnectionId, "logs");
            // Replay buffer to new client
            foreach (var ev in _buffer.GetAll())
                await Clients.Caller.SendAsync("log", ev);
        }
        // else: silent — connection open, no data. Page stays at "Waiting..."

        await base.OnConnectedAsync();
    }
}
