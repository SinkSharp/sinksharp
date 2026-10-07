using Microsoft.AspNetCore.SignalR;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard.Hubs;

/// <summary>
/// SignalR hub that pushes log events to connected dashboard clients.
/// Replays the recent event buffer when a new client connects.
/// </summary>
public sealed class LogHub : Hub
{
    private readonly LogBuffer _buffer;

    /// <summary>Creates a <see cref="LogHub"/> backed by the shared ring buffer.</summary>
    /// <param name="buffer">Ring buffer of recent log events to replay on connect.</param>
    public LogHub(LogBuffer buffer) => _buffer = buffer;

    /// <summary>
    /// Called when a dashboard client connects.
    /// Immediately sends the buffered recent events so the client
    /// sees history without waiting for new activity.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        foreach (var ev in _buffer.GetAll())
            await Clients.Caller.SendAsync("log", ev);
        await base.OnConnectedAsync();
    }
}
