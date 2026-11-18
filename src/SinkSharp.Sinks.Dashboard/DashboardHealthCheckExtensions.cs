using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using SinkSharp.Sinks.Dashboard.History;

namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// ASP.NET Core health check for the dashboard's history store — lets your own
/// <c>/health</c> endpoint, or a Kubernetes liveness/readiness probe, report on Redis
/// reachability without needing a dashboard open to notice. For the same check without
/// wiring up ASP.NET Core's health checks package at all, see the dashboard's own
/// <c>GET {dashboard}/health</c> endpoint (<see cref="History.HealthEndpoint"/>) — both
/// read the same <see cref="IDashboardHistoryStore.PingAsync"/>.
/// </summary>
public sealed class SinkSharpDashboardHealthCheck : IHealthCheck
{
    private readonly IDashboardHistoryStore _store;

    /// <summary>Creates the check against the <see cref="IDashboardHistoryStore"/> registered by
    /// <c>AddSinkSharpDashboard</c> or <c>AddSinkSharpDashboardRedis</c>.</summary>
    public SinkSharpDashboardHealthCheck(IDashboardHistoryStore store) => _store = store;

    /// <inheritdoc/>
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken ct = default)
    {
        // The in-memory default has nothing external to reach — always healthy.
        if (!_store.IsPersistent)
            return HealthCheckResult.Healthy(
                $"History store: {_store.Name} (in-process, no external dependency)");

        bool reachable;
        try { reachable = await _store.PingAsync(ct).ConfigureAwait(false); }
        catch { reachable = false; }

        return reachable
            ? HealthCheckResult.Healthy($"History store reachable: {_store.Name}")
            // Degraded, not Unhealthy: logging and the dashboard both keep working on the
            // pod's own local buffer while the store is down — nothing is actually broken,
            // the shared/persistent part of it is just temporarily unavailable.
            : HealthCheckResult.Degraded(
                $"History store unreachable: {_store.Name} — dashboard is serving each pod's local buffer only");
    }
}

/// <summary>
/// Extension method for wiring <see cref="SinkSharpDashboardHealthCheck"/> into ASP.NET
/// Core's health checks.
/// </summary>
public static class DashboardHealthCheckExtensions
{
    /// <summary>
    /// Adds a health check that reports whether the dashboard's configured history store
    /// (in-memory, or Redis Streams via <c>SinkSharp.Sinks.Dashboard.Redis</c>) is currently
    /// reachable. Requires <c>AddSinkSharpDashboard</c> or <c>AddSinkSharpDashboardRedis</c>
    /// to already have registered an <see cref="IDashboardHistoryStore"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddHealthChecks()
    ///     .AddSinkSharpDashboardHealthCheck();
    /// // ...
    /// app.MapHealthChecks("/health");
    /// </code>
    /// </example>
    /// <param name="builder">The <see cref="IHealthChecksBuilder"/> from <c>AddHealthChecks()</c>.</param>
    /// <param name="name">Name shown in the health report. Default: <c>sinksharp-dashboard</c>.</param>
    public static IHealthChecksBuilder AddSinkSharpDashboardHealthCheck(
        this IHealthChecksBuilder builder, string name = "sinksharp-dashboard")
        => builder.AddCheck<SinkSharpDashboardHealthCheck>(name, tags: ["sinksharp", "dashboard"]);
}
