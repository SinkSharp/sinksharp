using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core.Hosting;

/// <summary>
/// Registers with IHostedService — on app shutdown drains the queue
/// and flushes all sinks before the process exits.
///
/// Registered automatically by AddSinkSharp() in ServiceCollectionExtensions.
/// </summary>
public sealed class SinkSharpHostedService : IHostedService
{
    private readonly AsyncLogQueue _queue;
    private readonly ILogger<SinkSharpHostedService> _logger;

    /// <summary>Creates the hosted service that manages queue lifecycle.</summary>
    public SinkSharpHostedService(AsyncLogQueue queue,
        ILogger<SinkSharpHostedService> logger)
    {
        _queue  = queue;
        _logger = logger;
    }

    /// <summary>Starts the background drainer tasks. Called by the host on startup.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "[SinkSharp] Queue started. Capacity: 50 000 events.");
        return Task.CompletedTask;
    }

    /// <summary>Drains remaining events and stops all drainer tasks. Called by the host on shutdown.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "[SinkSharp] Shutting down — draining {Pending} pending events…",
            _queue.PendingCount);

        await _queue.DrainAndStopAsync(timeout: TimeSpan.FromSeconds(5));

        _logger.LogInformation(
            "[SinkSharp] Drained. Processed: {Processed:N0}  Dropped: {Dropped}",
            _queue.TotalProcessed, _queue.TotalDropped);
    }
}
