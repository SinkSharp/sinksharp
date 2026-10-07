using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core.Health;

/// <summary>
/// Extension methods to register SinkSharp health check with ASP.NET Core.
///
/// Usage in Program.cs:
///
///   // After AddSinkSharp() or after manually registering AsyncLogQueue in DI:
///   builder.Services.AddHealthChecks()
///       .AddSinkSharp();
///
///   app.MapHealthChecks("/health");
///
/// The health endpoint returns:
///   200 Healthy   — zero drops, queue pressure normal
///   200 Degraded  — queue building up but no drops yet
///   503 Unhealthy — events have been dropped (data loss)
/// </summary>
public static class HealthChecksBuilderExtensions
{
    /// <summary>
    /// Registers the SinkSharp health check.
    /// Requires AsyncLogQueue to be registered in DI (done automatically by AddSinkSharp()).
    /// </summary>
    /// <param name="builder">The IHealthChecksBuilder.</param>
    /// <param name="name">Health check name shown in the report. Default: "sinksharp".</param>
    /// <param name="warnAt">Pending queue depth that triggers Degraded. Default: 10 000.</param>
    /// <param name="unhealthyAt">Dropped event count that triggers Unhealthy. Default: 1.</param>
    /// <param name="tags">Optional tags for filtering (e.g. "logging", "ready").</param>
    public static IHealthChecksBuilder AddSinkSharp(
        this IHealthChecksBuilder builder,
        string name         = "sinksharp",
        int    warnAt       = 10_000,
        long   unhealthyAt  = 1,
        IEnumerable<string>? tags = null)
    {
        builder.Services.AddSingleton<SinkSharpHealthCheck>(sp =>
        {
            var queue = sp.GetRequiredService<AsyncLogQueue>();
            return new SinkSharpHealthCheck(queue, warnAt, unhealthyAt);
        });

        builder.Add(new HealthCheckRegistration(
            name:              name,
            factory:           sp => sp.GetRequiredService<SinkSharpHealthCheck>(),
            failureStatus:     HealthStatus.Unhealthy,
            tags:              tags,
            timeout:           TimeSpan.FromSeconds(2)));

        return builder;
    }
}
