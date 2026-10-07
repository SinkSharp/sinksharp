using SinkSharp.Core;
using SinkSharp.Core.Queue;

namespace SinkSharp.Sinks.Dashboard.Server;

/// <summary>
/// Defers queue access until after <see cref="SinkSharpBuilder.BuildLogger"/> completes.
/// The dashboard sink is registered before <c>BuildLogger</c> is called, so the queue
/// doesn't exist yet at registration time. This accessor resolves it lazily on first use.
/// </summary>
public sealed class LazyQueueAccessor
{
    private readonly SinkSharpBuilder _builder;
    private AsyncLogQueue? _queue;

    /// <summary>Creates a <see cref="LazyQueueAccessor"/> bound to the given builder.</summary>
    /// <param name="builder">The builder whose queue will be resolved lazily.</param>
    public LazyQueueAccessor(SinkSharpBuilder builder) => _builder = builder;

    /// <summary>The underlying queue, resolved on first access after <c>BuildLogger</c>.</summary>
    public AsyncLogQueue Queue => _queue ??= _builder.GetQueue();

    /// <summary>Total log events enqueued since startup.</summary>
    public long TotalEnqueued  => Queue.TotalEnqueued;

    /// <summary>Total log events processed through all sinks.</summary>
    public long TotalProcessed => Queue.TotalProcessed;

    /// <summary>Total log events dropped due to queue overflow.</summary>
    public long TotalDropped   => Queue.TotalDropped;

    /// <summary>Events currently pending in the queue.</summary>
    public int  PendingCount   => Queue.PendingCount;
}
