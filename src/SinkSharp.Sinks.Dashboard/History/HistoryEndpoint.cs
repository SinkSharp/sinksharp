using Microsoft.AspNetCore.Http;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard.History;

/// <summary>
/// Handler for <c>GET {dashboard}/history</c>, shared by the mounted dashboard and the
/// standalone <see cref="Server.DashboardServer"/>.
///
/// Query string: <c>cursor</c>, <c>count</c> (1-1000, default 200), <c>level</c>, <c>q</c>,
/// <c>corr</c>, <c>from</c>, <c>to</c> (ISO-8601).
/// </summary>
internal static class HistoryEndpoint
{
    private const int MaxCount = 1000;

    // A browser should not wait out a Redis command timeout to learn the store is down.
    private static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(3);

    public static async Task<IResult> HandleAsync(
        HttpRequest request, IDashboardHistoryStore store, LogBuffer buffer, CancellationToken ct)
    {
        var q = request.Query;

        var count = 200;
        if (int.TryParse(q["count"].FirstOrDefault(), out var c)) count = c;
        count = Math.Clamp(count, 1, MaxCount);

        var query = new DashboardHistoryQuery
        {
            Cursor        = NullIfEmpty(q["cursor"].FirstOrDefault()),
            Count         = count,
            Level         = NullIfEmpty(q["level"].FirstOrDefault()),
            Text          = NullIfEmpty(q["q"].FirstOrDefault()),
            CorrelationId = NullIfEmpty(q["corr"].FirstOrDefault()),
            From          = ParseTime(q["from"].FirstOrDefault()),
            To            = ParseTime(q["to"].FirstOrDefault()),
        };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (store.IsPersistent) timeout.CancelAfter(StoreTimeout);

            return Results.Json(await store.QueryAsync(query, timeout.Token));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.StatusCode(499);
        }
        catch (Exception) when (store.IsPersistent)
        {
            // Store unreachable (e.g. Redis down). Serve what this process still holds, and
            // say so. Only a first page makes sense here: a cursor from the store means
            // nothing to the buffer, so paging stops until the store is back.
            var local = query.Cursor is null
                ? await new InMemoryDashboardHistoryStore(buffer).QueryAsync(query, ct)
                : new DashboardHistoryPage();

            return Results.Json(new DashboardHistoryPage
            {
                Events     = local.Events,
                Cursor     = null,
                HasMore    = false,
                Scanned    = local.Scanned,
                Store      = store.Name,
                Persistent = store.IsPersistent,
                Available  = false,
            });
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static DateTimeOffset? ParseTime(string? s) =>
        DateTimeOffset.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;
}
