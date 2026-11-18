using Microsoft.AspNetCore.Http;
using SinkSharp.Sinks.Dashboard.Models;

namespace SinkSharp.Sinks.Dashboard.History;

/// <summary>
/// Handler for <c>GET {dashboard}/health</c>, shared by the mounted dashboard and the
/// standalone <see cref="Server.DashboardServer"/>.
///
/// This is separate from the dashboard UI's own footer label: that reflects what the
/// last connected browser was told, which can be out of date (or there may be no
/// browser open at all). This endpoint runs a fresh check on every call, so it is the
/// one meant for uptime probes, dashboards-about-the-dashboard, or a quick <c>curl</c>
/// when you just want to know whether Redis is reachable right now.
/// </summary>
internal static class HealthEndpoint
{
    // A probe should not wait out a full Redis command timeout to get an answer.
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(2);

    public static async Task<IResult> HandleAsync(IDashboardHistoryStore store, CancellationToken ct)
    {
        bool reachable;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PingTimeout);
            reachable = await store.PingAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // Never let a health probe itself throw or hang.
            reachable = false;
        }

        return Results.Json(new DashboardHealth
        {
            HistoryStore        = store.Name,
            HistoryPersistent   = store.IsPersistent,
            HistoryReachable    = reachable,
            HistoryTotalWritten = store.TotalWritten,
            HistoryTotalDropped = store.TotalDropped,
        });
    }
}
