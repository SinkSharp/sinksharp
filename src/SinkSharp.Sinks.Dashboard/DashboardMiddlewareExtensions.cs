using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using SinkSharp.Sinks.Dashboard.Hubs;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Core.Queue;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Extension methods for mounting the SinkSharp dashboard on an existing
/// ASP.NET Core application — no separate server or port needed.
/// </summary>
public static class DashboardMiddlewareExtensions
{
    /// <summary>
    /// Registers SignalR and the dashboard buffer in the DI container.
    /// Call this inside <c>builder.Services</c> before <c>builder.Build()</c>.
    /// </summary>
    /// <param name="services">The application's service collection.</param>
    /// <param name="sink">The <see cref="DashboardSink"/> created by <see cref="DashboardExtensions.WithDashboard"/>.</param>
    public static IServiceCollection AddSinkSharpDashboard(
        this IServiceCollection services,
        DashboardSink sink)
    {
        services.AddSignalR();
        services.AddSingleton(sink);
        services.AddSingleton(sink.Buffer);
        return services;
    }

    /// <summary>
    /// Mounts the SinkSharp real-time log dashboard on the existing application
    /// at <c>{pathPrefix}/</c> — exactly like <c>app.UseSwaggerUI()</c>.
    /// <para>
    /// Example: <c>app.UseSinkSharpDashboard("/sinksharp/dashboard")</c>
    /// makes the dashboard available at
    /// <c>https://localhost:5001/sinksharp/dashboard</c>.
    /// </para>
    /// </summary>
    /// <param name="app">The web application to mount the dashboard on.</param>
    /// <param name="pathPrefix">
    /// URL prefix for all dashboard routes. Default: <c>/sinksharp/dashboard</c>.
    /// Must start with <c>/</c> and must NOT end with <c>/</c>.
    /// </param>
    /// <returns>The same <see cref="WebApplication"/> for chaining.</returns>
    public static WebApplication UseSinkSharpDashboard(
        this WebApplication app,
        string pathPrefix = "/sinksharp/dashboard")
    {
        // Resolve the sink and wire the hub context into it
        var sink   = app.Services.GetRequiredService<DashboardSink>();
        var hubCtx = app.Services.GetRequiredService<IHubContext<LogHub>>();
        sink.SetHubContext(hubCtx);

        // Wire the queue so stats endpoint can report totalEnqueued/Processed/Dropped
        var queue = app.Services.GetService<SinkSharp.Core.Queue.AsyncLogQueue>();
        if (queue is not null)
            sink.SetQueue(queue);

        // Dashboard UI — serves the self-contained HTML page.
        // JS derives hub and stats URLs from window.location.pathname at runtime,
        // so PathBase, reverse proxies and any path prefix work automatically.
        app.MapGet(pathPrefix, () =>
            Results.Content(DashboardHtml.Content, "text/html"));

        // SignalR hub — real-time event stream
        app.MapHub<LogHub>($"{pathPrefix}/hub");

        // REST stats endpoint
        app.MapGet($"{pathPrefix}/stats", (LogBuffer buf, DashboardSink s) =>
            Results.Json(new DashboardStats
            {
                TotalEnqueued  = s.QueueStats?.TotalEnqueued  ?? 0,
                TotalProcessed = s.QueueStats?.TotalProcessed ?? 0,
                TotalDropped   = s.QueueStats?.TotalDropped   ?? 0,
                PendingInQueue = s.QueueStats?.PendingCount   ?? 0,
                ErrorCount     = buf.ErrorCount,
                WarnCount      = buf.WarnCount,
                InfoCount      = buf.InfoCount,
                UptimeSeconds  = s.UptimeSeconds,
            }));

        // Print dashboard URL to console on startup
        Console.WriteLine($"[SinkSharp Dashboard] → {app.Urls.FirstOrDefault() ?? "http://localhost"}{pathPrefix}");

        return app;
    }
}
