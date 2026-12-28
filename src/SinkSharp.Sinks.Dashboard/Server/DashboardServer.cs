using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SinkSharp.Sinks.Dashboard;
using SinkSharp.Sinks.Dashboard.History;
using SinkSharp.Sinks.Dashboard.Hubs;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard.Server;

/// <summary>
/// Standalone embedded Kestrel server for the SinkSharp dashboard.
/// Use this for Worker Services and Console apps that have no ASP.NET Core
/// HTTP pipeline. For Web APIs and Minimal APIs use
/// <see cref="DashboardMiddlewareExtensions.UseSinkSharpDashboard"/> instead —
/// it mounts on the existing host at a path like <c>/sinksharp/dashboard</c>.
/// </summary>
public sealed class DashboardServer : IAsyncDisposable
{
    private readonly DashboardSink _sink;
    private readonly int           _port;
    private readonly Stopwatch     _uptime = Stopwatch.StartNew();
    private WebApplication?        _app;

    private readonly TaskCompletionSource _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Awaitable task that completes when the server is ready to accept connections.</summary>
    public Task Ready => _ready.Task;

    private readonly SinkSharp.Core.Queue.AsyncLogQueue? _queue;

    /// <summary>
    /// Optional persistent history store (e.g. <c>RedisStreamHistoryStore</c> from
    /// <c>SinkSharp.Sinks.Dashboard.Redis</c>). When <c>null</c>, history is the
    /// in-process buffer. The caller owns the store and disposes it.
    /// </summary>
    public IDashboardHistoryStore? HistoryStore { get; init; }

    /// <summary>
    /// Milliseconds between catch-up polls while the dashboard cannot receive events live
    /// (e.g. the history store or SignalR backplane is unreachable). Default: 4000.
    /// </summary>
    public int CatchUpIntervalMs { get; init; } = 4000;

    /// <summary>Events requested per catch-up poll while degraded. Default: 200.</summary>
    public int CatchUpCount { get; init; } = 200;

    /// <summary>Creates a standalone dashboard server on the given port.</summary>
    /// <param name="sink">The <see cref="DashboardSink"/> from <see cref="DashboardExtensions.WithDashboard(SinkSharp.Core.SinkSharpBuilder, out DashboardSink, int)"/>.</param>
    /// <param name="port">Port to listen on. Default: 5341.</param>
    /// <param name="queue">
    /// The <see cref="SinkSharp.Core.Queue.AsyncLogQueue"/> from the host — required for stats
    /// to show real enqueued/processed counts. Pass <c>builder.GetQueue()</c> (console) or
    /// resolve from host DI (worker service). Cannot be resolved from the embedded Kestrel DI.
    /// </param>
    public DashboardServer(DashboardSink sink, int port = 5341,
        SinkSharp.Core.Queue.AsyncLogQueue? queue = null)
    {
        _sink  = sink;
        _port  = port;
        _queue = queue;
    }

    /// <summary>
    /// Starts the embedded Kestrel server and wires the SignalR hub context into the sink.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    public async Task StartAsync(CancellationToken ct = default)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(o => o.ListenLocalhost(_port));
        builder.Logging.ClearProviders();

        builder.Services.AddSignalR();
        builder.Services.AddSingleton(_sink.Buffer);
        builder.Services.AddSingleton(_sink);
        // DashboardTokenStore is required by LogHub — null = open access (no token auth)
        builder.Services.AddSingleton(new DashboardTokenStore(null));

        var history = HistoryStore ?? new InMemoryDashboardHistoryStore(_sink.Buffer);
        builder.Services.AddSingleton(history);
        _sink.SetHistoryStore(history);

        _app = builder.Build();

        _app.MapHub<LogHub>("/hub");

        _app.MapGet("/stats", (DashboardSink s) => Results.Json(new DashboardStats
        {
            TotalEnqueued  = s.QueueStats?.TotalEnqueued  ?? 0,
            TotalProcessed  = s.QueueStats?.TotalProcessed ?? 0,
            BufferCapacity  = _sink.Buffer.Capacity,
            TotalDropped   = s.QueueStats?.TotalDropped   ?? 0,
            PendingInQueue = s.QueueStats?.PendingCount   ?? 0,
            ErrorCount     = s.Buffer.ErrorCount,
            WarnCount      = s.Buffer.WarnCount,
            InfoCount      = s.Buffer.InfoCount,
            UptimeSeconds  = s.UptimeSeconds,
            HistoryStore        = history.Name,
            HistoryPersistent   = history.IsPersistent,
            HistoryTotalWritten = history.TotalWritten,
            HistoryTotalDropped = history.TotalDropped,
        }));

        _app.MapGet("/history", (HttpRequest req, CancellationToken ct) =>
            HistoryEndpoint.HandleAsync(req, history, _sink.Buffer, ct));

        _app.MapGet("/health", (CancellationToken ct) => HealthEndpoint.HandleAsync(history, ct));

        // Standalone server — paths are relative (no prefix), no auth configured
        _app.MapGet("/", () =>
            Results.Content(
                DashboardHtml.Content
                    .Replace("__SINKSHARP_PATH__", "")
                    .Replace("__AUTH_MODE__", "none")
                    .Replace("__CATCHUP_INTERVAL_MS__", CatchUpIntervalMs.ToString())
                    .Replace("__CATCHUP_COUNT__", CatchUpCount.ToString())
                    .Replace("__CORE_VERSION__", DashboardHtml.CoreVersion)
                    .Replace("__DASHBOARD_VERSION__", DashboardHtml.DashboardVersion),
                "text/html"));

        var hubCtx = _app.Services.GetRequiredService<IHubContext<LogHub>>();
        _sink.SetHubContext(hubCtx);

        // Wire queue — use the one passed to constructor (host DI queue)
        // The embedded Kestrel DI container is separate from the host container
        // so we cannot resolve it from _app.Services
        if (_queue is not null)
            _sink.SetQueue(_queue);

        await _app.StartAsync(ct);
        _ready.TrySetResult();

        Console.WriteLine($"[SinkSharp Dashboard] -> http://localhost:{_port}");
    }

    /// <summary>Stops the embedded server gracefully.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.StopAsync();

        // Push anything still queued for a persistent history store before exit.
        if (HistoryStore is not null)
        {
            try { await HistoryStore.FlushAsync(); }
            catch { /* best-effort at shutdown */ }
        }
    }
}
