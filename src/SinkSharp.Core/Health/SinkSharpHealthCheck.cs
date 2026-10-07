using Microsoft.Extensions.Diagnostics.HealthChecks;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core.Health;

/// <summary>
/// ASP.NET Core IHealthCheck for the SinkSharp logging pipeline.
/// 
/// Reports:
///   Healthy   — queue running normally, zero drops
///   Degraded  — queue pressure building (pending > warning threshold)
///   Unhealthy — events have been dropped (totalDropped > 0)
///
/// Register with one line:
///   builder.Services.AddHealthChecks()
///       .AddSinkSharp();          // default thresholds
///   -- or --
///   builder.Services.AddHealthChecks()
///       .AddSinkSharp(warnAt: 5_000, unhealthyAt: 1);  // custom
///
/// Expose via:
///   app.MapHealthChecks("/health");           // simple
///   app.MapHealthChecks("/health/detail",     // JSON detail
///       new HealthCheckOptions { ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse });
/// </summary>
public sealed class SinkSharpHealthCheck : IHealthCheck
{
    private readonly AsyncLogQueue _queue;
    private readonly int _pendingWarnThreshold;
    private readonly long _droppedUnhealthyThreshold;

    /// <summary>Creates a health check for the given queue.</summary>
    /// <param name="queue">The queue to monitor.</param>
    /// <param name="pendingWarnThreshold">Pending event count above which the check returns Degraded.</param>
    /// <param name="droppedUnhealthyThreshold">Dropped event count above which the check returns Unhealthy.</param>
    public SinkSharpHealthCheck(
        AsyncLogQueue queue,
        int pendingWarnThreshold      = 10_000,
        long droppedUnhealthyThreshold = 1)
    {
        _queue                    = queue;
        _pendingWarnThreshold     = pendingWarnThreshold;
        _droppedUnhealthyThreshold = droppedUnhealthyThreshold;
    }

    /// <summary>Returns Healthy, Degraded, or Unhealthy based on queue depth and dropped event count.</summary>
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var enqueued  = _queue.TotalEnqueued;
        var processed = _queue.TotalProcessed;
        var dropped   = _queue.TotalDropped;
        var pending   = _queue.PendingCount;

        var dropRate = enqueued > 0
            ? (double)dropped / enqueued
            : 0.0;

        var data = new Dictionary<string, object>
        {
            ["totalEnqueued"]  = enqueued,
            ["totalProcessed"] = processed,
            ["totalDropped"]   = dropped,
            ["pendingInQueue"] = pending,
            ["dropRate"]       = $"{dropRate:P2}",
        };

        // Unhealthy — logs have been dropped (data loss)
        if (dropped >= _droppedUnhealthyThreshold)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                description: $"SinkSharp dropped {dropped:N0} log events. " +
                             $"Drop rate: {dropRate:P2}. " +
                             $"Check sink performance or increase queue capacity.",
                data: data));
        }

        // Degraded — queue pressure building up (sink slower than log rate)
        if (pending >= _pendingWarnThreshold)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                description: $"SinkSharp queue pressure: {pending:N0} events pending. " +
                             $"Sink may be slow. No drops yet.",
                data: data));
        }

        // Healthy
        return Task.FromResult(HealthCheckResult.Healthy(
            description: $"SinkSharp healthy. " +
                         $"Processed: {processed:N0}  Dropped: {dropped}  Pending: {pending}",
            data: data));
    }
}
