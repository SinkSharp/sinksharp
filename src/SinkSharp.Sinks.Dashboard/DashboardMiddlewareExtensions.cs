using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SinkSharp.Sinks.Dashboard.History;
using SinkSharp.Sinks.Dashboard.Hubs;
using SinkSharp.Sinks.Dashboard.Models;
using SinkSharp.Core.Queue;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Extension methods to register and mount the SinkSharp real-time log dashboard.
/// </summary>
/// <remarks>
/// Typical usage:
/// <code>
/// builder.Services.AddSinkSharpDashboard(dashSink);
/// app.UseSinkSharpDashboard("/sinksharp/dashboard");
/// </code>
/// For multi-pod / Kubernetes deployments use
/// <see cref="AddSinkSharpDashboardRedis"/> to add a Redis SignalR backplane.
/// </remarks>
public static class DashboardMiddlewareExtensions
{
    /// <summary>
    /// Registers the SinkSharp dashboard services for a single-pod deployment
    /// (in-memory SignalR, no external backplane required).
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to register services into.</param>
    /// <param name="sink">
    /// The <see cref="DashboardSink"/> instance created by
    /// <c>.WithDashboard(out dashSink)</c> in the SinkSharp builder.
    /// </param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddSinkSharpDashboard(
        this IServiceCollection services, DashboardSink sink)
    {
        services.AddSignalR();
        services.AddSingleton(sink);
        services.AddSingleton(sink.Buffer);
        if (!services.Any(d => d.ServiceType == typeof(DashboardTokenStore)))
            services.AddSingleton(new DashboardTokenStore(null));
        AddDefaultHistoryStore(services);
        return services;
    }

    /// <summary>
    /// Registers the SinkSharp dashboard services with a Redis SignalR backplane for
    /// multi-pod / Kubernetes deployments. Merges log streams from all replicas into
    /// a single dashboard view. Safe to reuse your existing Redis instance — session
    /// cache, distributed cache, and rate limiting use different key patterns than the
    /// SignalR backplane. If other SignalR apps share the same Redis instance, give
    /// each its own channel prefix via <paramref name="configureSignalR"/> (a standard
    /// SignalR setting, not something this method sets automatically).
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to register services into.</param>
    /// <param name="sink">The <see cref="DashboardSink"/> instance from the SinkSharp builder.</param>
    /// <param name="configureSignalR">
    /// Callback to add the Redis backplane, e.g.
    /// <c>signalR => signalR.AddStackExchangeRedis(...)</c>.
    /// Requires the <c>Microsoft.AspNetCore.SignalR.StackExchangeRedis</c> NuGet package.
    /// </param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddSinkSharpDashboardRedis(
        this IServiceCollection services, DashboardSink sink,
        Action<ISignalRServerBuilder> configureSignalR)
    {
        services.AddSingleton(sink);
        services.AddSingleton(sink.Buffer);
        if (!services.Any(d => d.ServiceType == typeof(DashboardTokenStore)))
            services.AddSingleton(new DashboardTokenStore(null));
        var signalRBuilder = services.AddSignalR();
        configureSignalR(signalRBuilder);
        AddDefaultHistoryStore(services);
        return services;
    }

    // In-memory history unless a persistent store (e.g. Redis Streams from
    // SinkSharp.Sinks.Dashboard.Redis) has been or is later registered — TryAdd never
    // replaces an existing registration, and the Redis package replaces this one.
    private static void AddDefaultHistoryStore(IServiceCollection services) =>
        services.TryAddSingleton<IDashboardHistoryStore>(sp =>
            new InMemoryDashboardHistoryStore(sp.GetRequiredService<LogBuffer>()));

    /// <summary>
    /// Mounts the SinkSharp real-time log dashboard on the given path of your existing
    /// ASP.NET Core application — same host, same port, no extra server or process.
    /// </summary>
    /// <param name="app">The <see cref="WebApplication"/> to mount the dashboard on.</param>
    /// <param name="pathPrefix">
    /// The URL path at which the dashboard is served.
    /// Default: <c>/sinksharp/dashboard</c>.
    /// Works automatically with <c>app.UsePathBase()</c>, reverse proxies, and Kubernetes ingress.
    /// </param>
    /// <param name="configure">
    /// Optional callback to configure authentication and access control via
    /// <see cref="DashboardOptions"/>. When <c>null</c>, the dashboard is open (no auth).
    /// </param>
    /// <returns>The same <see cref="WebApplication"/> for chaining.</returns>
    /// <example>
    /// <code>
    /// // No auth — open dashboard
    /// app.UseSinkSharpDashboard("/sinksharp/dashboard");
    ///
    /// // Bearer JWT — integrate with your existing JWT middleware
    /// app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    ///     opts.RequireAuthorization("AdminOnly"));
    ///
    /// // Shared token — no AddAuthentication() needed
    /// app.UseSinkSharpDashboard("/sinksharp/dashboard", opts =>
    ///     opts.UseToken(Configuration["Dashboard:Token"]));
    /// </code>
    /// </example>
    public static WebApplication UseSinkSharpDashboard(
        this WebApplication app,
        string pathPrefix = "/sinksharp/dashboard",
        Action<DashboardOptions>? configure = null)
    {
        var opts = new DashboardOptions();
        configure?.Invoke(opts);

        // Determine auth mode — injected into HTML so JS knows which strategy to use
        var authMode = opts._accessToken is not null ? "token"
                     : opts.UseAuthorization        ? "bearer"
                     : "none";

        var tokenStore = opts._accessToken is not null
            ? new DashboardTokenStore(opts._accessToken)
            : app.Services.GetRequiredService<DashboardTokenStore>();

        var sink   = app.Services.GetRequiredService<DashboardSink>();
        // Before anything else touches SignalR: creating its services already logs.
        sink.SetSelfPath(opts.IncludeOwnRequests ? null : pathPrefix);
        var hubCtx = app.Services.GetRequiredService<IHubContext<LogHub>>();
        sink.SetHubContext(hubCtx);
        sink.SetTokenStore(tokenStore);

        var history = app.Services.GetService<IDashboardHistoryStore>()
                   ?? new InMemoryDashboardHistoryStore(sink.Buffer);
        sink.SetHistoryStore(history);

        var queue = app.Services.GetService<AsyncLogQueue>();
        if (queue is not null)
            sink.SetQueue(queue);

        // IP allowlist
        if (opts.AllowedIpRanges.Length > 0)
        {
            var allowed = ParseCidrs(opts.AllowedIpRanges);
            app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments(pathPrefix))
                {
                    var ip = ctx.Connection.RemoteIpAddress;
                    if (ip is null || !IsAllowed(ip, allowed))
                    { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsync("Forbidden"); return; }
                }
                await next();
            });
        }

        // Basic auth
        if (opts.BasicAuthUser is not null)
        {
            var u = opts.BasicAuthUser; var p = opts.BasicAuthPassword ?? "";
            app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments(pathPrefix) && !TryBasicAuth(ctx.Request, u, p))
                {
                    ctx.Response.StatusCode = 401;
                    ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"SinkSharp Dashboard\"";
                    await ctx.Response.WriteAsync("Unauthorized"); return;
                }
                await next();
            });
        }

        // token mode: validate simple secret on stats, return zeros not 401
        if (authMode == "token")
        {
            app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments($"{pathPrefix}/stats"))
                {
                    var t = ctx.Request.Headers["X-SinkSharp-Token"].FirstOrDefault()
                         ?? ctx.Request.Query["access_token"].FirstOrDefault();
                    if (!tokenStore.IsValid(t))
                    { await ctx.Response.WriteAsJsonAsync(new DashboardStats()); return; }
                }
                else if (ctx.Request.Path.StartsWithSegments($"{pathPrefix}/history"))
                {
                    var t = ctx.Request.Headers["X-SinkSharp-Token"].FirstOrDefault()
                         ?? ctx.Request.Query["access_token"].FirstOrDefault();
                    if (!tokenStore.IsValid(t))
                    { await ctx.Response.WriteAsJsonAsync(new DashboardHistoryPage { Store = history.Name }); return; }
                }
                else if (ctx.Request.Path.StartsWithSegments($"{pathPrefix}/health"))
                {
                    var t = ctx.Request.Headers["X-SinkSharp-Token"].FirstOrDefault()
                         ?? ctx.Request.Query["access_token"].FirstOrDefault();
                    if (!tokenStore.IsValid(t))
                    { await ctx.Response.WriteAsJsonAsync(new DashboardHealth { HistoryStore = history.Name, HistoryPersistent = history.IsPersistent }); return; }
                }
                await next();
            });
        }

        // UI — NEVER protected. Page must always load so token bar can appear.
        // Only hub + stats get RequireAuthorization in bearer mode.
        // UI — always accessible, auth mode injected into HTML
        var html  = DashboardHtml.Content
            .Replace("__AUTH_MODE__", authMode)
            .Replace("__CATCHUP_INTERVAL_MS__", opts.CatchUpIntervalMs.ToString())
            .Replace("__CATCHUP_COUNT__", opts.CatchUpCount.ToString())
            .Replace("__CORE_VERSION__", DashboardHtml.CoreVersion)
            .Replace("__DASHBOARD_VERSION__", DashboardHtml.DashboardVersion);
        var ui    = app.MapGet(pathPrefix, () => Results.Content(html, "text/html"));

        // Hub and stats
        var hub   = app.MapHub<LogHub>($"{pathPrefix}/hub");
        var stats = app.MapGet($"{pathPrefix}/stats", (LogBuffer buf, DashboardSink s) =>
            Results.Json(new DashboardStats
            {
                TotalEnqueued  = s.QueueStats?.TotalEnqueued  ?? 0,
                TotalProcessed = s.QueueStats?.TotalProcessed ?? 0,
                TotalDropped   = s.QueueStats?.TotalDropped   ?? 0,
                PendingInQueue = s.QueueStats?.PendingCount   ?? 0,
                ErrorCount     = buf.ErrorCount,
                WarnCount      = buf.WarnCount,
                InfoCount      = buf.InfoCount,
                BufferCapacity = buf.Capacity,
                UptimeSeconds  = s.UptimeSeconds,
                HistoryStore        = history.Name,
                HistoryPersistent   = history.IsPersistent,
                HistoryTotalWritten = history.TotalWritten,
                HistoryTotalDropped = history.TotalDropped,
            }));

        // History paging ("Load older") — same protection as hub + stats.
        var hist = app.MapGet($"{pathPrefix}/history", (HttpRequest req, CancellationToken ct) =>
            HistoryEndpoint.HandleAsync(req, history, sink.Buffer, ct));

        // Monitoring-oriented check of the history store, independent of any open dashboard —
        // for uptime probes and a quick curl, not the dashboard's own footer (which reflects
        // what the last connected browser was told, and can be stale with none open).
        var health = app.MapGet($"{pathPrefix}/health", (CancellationToken ct) =>
            HealthEndpoint.HandleAsync(history, ct));

        // bearer mode: RequireAuthorization on hub + stats ONLY — never on UI page
        if (opts.UseAuthorization)
        {
            if (opts._rolePolicy is { Length: > 0 })
            {
                var ra = new AuthorizeAttribute { Roles = string.Join(",", opts._rolePolicy) };
                hub.RequireAuthorization(ra); stats.RequireAuthorization(ra); hist.RequireAuthorization(ra); health.RequireAuthorization(ra);
            }
            else if (opts.PolicyName is not null)
            { hub.RequireAuthorization(opts.PolicyName); stats.RequireAuthorization(opts.PolicyName); hist.RequireAuthorization(opts.PolicyName); health.RequireAuthorization(opts.PolicyName); }
            else
            { hub.RequireAuthorization(); stats.RequireAuthorization(); hist.RequireAuthorization(); health.RequireAuthorization(); }
        }

        if (opts.EndpointConfig is not null)
        { opts.EndpointConfig(ui); opts.EndpointConfig(hub); opts.EndpointConfig(stats); opts.EndpointConfig(hist); opts.EndpointConfig(health); }

        // The bound addresses are only known once the server has started; printing here
        // (as 1.0.5 did) always showed "http://localhost" with no port. ASCII arrow: the
        // Unicode one rendered as garbage in Windows PowerShell.
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            try
            {
                var address = (app.Urls.FirstOrDefault() ?? "http://localhost").TrimEnd('/')
                    .Replace("://[::]", "://localhost").Replace("://0.0.0.0", "://localhost")
                    .Replace("://+", "://localhost").Replace("://*", "://localhost");
                Console.WriteLine($"[SinkSharp Dashboard] -> {address}{pathPrefix}");
            }
            catch { /* never fail startup over a banner */ }
        });
        return app;
    }

    private static List<(System.Net.IPAddress N, int P)> ParseCidrs(string[] ranges)
    {
        var r = new List<(System.Net.IPAddress, int)>();
        foreach (var s in ranges)
        {
            var p = s.Split('/');
            if (System.Net.IPAddress.TryParse(p[0], out var ip))
                r.Add((ip, p.Length > 1 ? int.Parse(p[1]) : 32));
        }
        return r;
    }

    private static bool IsAllowed(System.Net.IPAddress remote, List<(System.Net.IPAddress N, int P)> cidrs)
    {
        foreach (var (network, prefix) in cidrs)
        {
            if (remote.AddressFamily != network.AddressFamily) continue;
            var rem = remote.GetAddressBytes(); var net = network.GetAddressBytes();
            var full = prefix / 8; var bits = prefix % 8; var ok = true;
            for (var i = 0; i < full && ok; i++) if (rem[i] != net[i]) ok = false;
            if (ok && bits > 0) { var m = (byte)(0xFF << (8-bits)); if ((rem[full]&m) != (net[full]&m)) ok=false; }
            if (ok) return true;
        }
        return false;
    }

    private static bool TryBasicAuth(HttpRequest req, string user, string pass)
    {
        var h = req.Headers.Authorization.FirstOrDefault();
        if (h is null || !h.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        try { var d = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(h["Basic ".Length..]));
              var c = d.IndexOf(':'); return c>=0 && d[..c]==user && d[(c+1)..]==pass; }
        catch { return false; }
    }
}
