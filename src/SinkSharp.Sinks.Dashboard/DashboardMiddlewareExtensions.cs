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
    /// Use this for <b>single-instance deployments</b> — local development,
    /// single-pod, Docker single container, or any setup with one running instance.
    /// </summary>
    /// <remarks>
    /// Deployment guide:
    /// <list type="bullet">
    ///   <item><b>Local dev / single pod</b>       → use <see cref="AddSinkSharpDashboard"/></item>
    ///   <item><b>Multi-pod / Kubernetes replicas</b> → use <see cref="AddSinkSharpDashboardRedis"/> with your existing Redis</item>
    /// </list>
    /// Both methods register the same endpoints — only the SignalR transport differs.
    /// </remarks>
    /// <param name="services">The application's service collection.</param>
    /// <param name="sink">The <see cref="DashboardSink"/> created by WithDashboard().</param>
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

    /// <summary>
    /// Registers SignalR with a Redis backplane for multi-pod / Kubernetes deployments.
    /// Use this when your app runs more than one replica so all pods stream logs
    /// to the same dashboard session.
    /// <para>
    /// Requires the <c>Microsoft.AspNetCore.SignalR.StackExchangeRedis</c> NuGet package
    /// installed in <b>your application project</b> (not in SinkSharp itself — keeping
    /// Redis an optional dependency).
    /// </para>
    /// <para>
    /// Safe to reuse your existing Redis instance — use a unique <c>channelPrefix</c>
    /// per app to keep log streams isolated from each other and from your existing
    /// session cache, distributed cache, and rate limiting keys.
    /// </para>
    /// </summary>
    /// <param name="services">The application service collection.</param>
    /// <param name="sink">The <see cref="DashboardSink"/> created by WithDashboard().</param>
    /// <param name="configureSignalR">
    /// Action to configure the <see cref="ISignalRServerBuilder"/> — wire your Redis
    /// backplane here using <c>AddStackExchangeRedis()</c> from the
    /// <c>Microsoft.AspNetCore.SignalR.StackExchangeRedis</c> package.
    /// </param>
    /// <example>
    /// <code>
    /// // 1. Install in YOUR project (not in SinkSharp):
    /// //    dotnet add package Microsoft.AspNetCore.SignalR.StackExchangeRedis
    ///
    /// // 2. Register:
    /// builder.Services.AddSinkSharpDashboardRedis(dashSink, signalR =>
    ///     signalR.AddStackExchangeRedis(
    ///         Configuration["Redis:ConnectionString"],
    ///         options => options.Configuration.ChannelPrefix =
    ///             StackExchange.Redis.RedisChannel.Literal("MyApp.SinkSharp")));
    /// </code>
    /// </example>
    public static IServiceCollection AddSinkSharpDashboardRedis(
        this IServiceCollection services,
        DashboardSink sink,
        Action<ISignalRServerBuilder> configureSignalR)
    {
        services.AddSingleton(sink);
        services.AddSingleton(sink.Buffer);

        // AddSignalR() returns ISignalRServerBuilder.
        // The consumer calls .AddStackExchangeRedis() on it from their own project
        // — SinkSharp.Sinks.Dashboard does not reference StackExchangeRedis directly,
        // keeping it a true optional dependency.
        var signalRBuilder = services.AddSignalR();
        configureSignalR(signalRBuilder);

        return services;
    }

}