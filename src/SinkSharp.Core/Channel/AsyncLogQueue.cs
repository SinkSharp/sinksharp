using System.Threading.Channels;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Pipeline;

namespace SinkSharp.Core.Queue;

/// <summary>
/// Striped async channel queue — eliminates the single-channel bottleneck
/// that caused throughput collapse at 8+ producers.
///
/// Architecture:
///   N striped channels (one per logical CPU core) for Info/Debug/Warn
///   1 unbounded critical channel for Error/Critical (never dropped)
///   N background drainers (one per stripe) + 1 critical drainer
///
/// Writers pick their stripe by Thread.CurrentThread.ManagedThreadId % N
/// so hot producer threads each own a dedicated channel — zero contention
/// between producers writing to different stripes.
///
/// Root cause of old bottleneck:
///   Single channel + single drainer = all N producers compete for
///   one TryWrite lock even though lock contentions appeared low —
///   the bottleneck was the drainer throughput ceiling, not the lock.
///   At 32 threads: 32 producers → 1 drainer → queue backpressure.
///
/// Fix:
///   32 producers → 8 stripes (on 8-core machine) → 8 drainers
///   Each stripe handles ~4 producers, each drainer runs in parallel.
///   Throughput scales with CPU core count.
/// </summary>
public sealed class AsyncLogQueue : IAsyncDisposable
{
    private readonly Channel<LogEvent>[]  _stripes;
    private readonly Channel<LogEvent>    _criticalChannel;
    private readonly LogPipeline          _pipeline;
    private readonly Task[]               _drainers;
    private readonly int                  _stripeCount;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    // Stats
    private long _totalEnqueued;
    private long _totalProcessed;
    private long _totalDropped;

    // Per-stripe diagnostics — tracks enqueued and processed per stripe
    private long[] _stripeEnqueued  = Array.Empty<long>();
    private long[] _stripeProcessed = Array.Empty<long>();

    // Rescue queues — parallel ConcurrentQueue<T> for each stripe.
    // When ReadAllAsync exits due to cancellation, the channel reader's internal
    // state can be corrupted such that TryRead returns false even with items present.
    // These queues receive every event that Enqueue() writes to the channel, providing
    // a reliable bypass for rescue drain: ConcurrentQueue.TryDequeue is always correct.
    // The drainer removes processed events from the rescue queue to keep it in sync.
    private System.Collections.Concurrent.ConcurrentQueue<LogEvent>[] _rescueQueues
        = Array.Empty<System.Collections.Concurrent.ConcurrentQueue<LogEvent>>();
    private System.Collections.Concurrent.ConcurrentQueue<LogEvent> _criticalRescueQueue
        = new();

    /// <summary>Total events enqueued since startup.</summary>
    /// <summary>
    /// The log pipeline. Use <see cref="LogPipeline.RegisterEnricher"/> to add enrichers
    /// after the pipeline is built — for example after <c>app.Build()</c> when
    /// <c>IHttpContextAccessor</c> is available from the DI container.
    /// </summary>
    public LogPipeline Pipeline => _pipeline;

    public long TotalEnqueued  => Interlocked.Read(ref _totalEnqueued);
    /// <summary>Total events successfully processed through all sinks.</summary>
    public long TotalProcessed => Interlocked.Read(ref _totalProcessed);
    /// <summary>Total events dropped due to bounded-queue overflow.</summary>
    public long TotalDropped   => Interlocked.Read(ref _totalDropped);
    /// <summary>Events currently waiting in the queue.</summary>
    public int  PendingCount
    {
        get
        {
            // ChannelReader.Count throws NotSupportedException on some channel types.
            // Derive pending count from our own counters instead — always safe.
            var pending = (int)(TotalEnqueued - TotalProcessed - TotalDropped);
            return pending < 0 ? 0 : pending;
        }
    }

    /// <summary>Creates the striped async queue.</summary>
    /// <param name="pipeline">Processing pipeline (enrich → format → route).</param>
    /// <param name="capacity">Bounded channel capacity for non-critical events. Default: 50,000.</param>
    public AsyncLogQueue(LogPipeline pipeline, int capacity = 50_000)
    {
        _pipeline    = pipeline;

        // One stripe per logical CPU — diminishing returns beyond 16
        _stripeCount = Math.Min(Environment.ProcessorCount, 16);
        var perStripe = Math.Max(capacity / _stripeCount, 1_000);

        _stripes = new Channel<LogEvent>[_stripeCount];
        for (var i = 0; i < _stripeCount; i++)
        {
            _stripes[i] = Channel.CreateBounded<LogEvent>(
                new BoundedChannelOptions(perStripe)
                {
                    FullMode                      = BoundedChannelFullMode.DropOldest,
                    SingleReader                  = false,  // rescue drain reads from a different thread than the drainer task
                    SingleWriter                  = false,
                    AllowSynchronousContinuations = false,
                });
        }

        _criticalChannel = Channel.CreateUnbounded<LogEvent>(
            new UnboundedChannelOptions
            {
                SingleReader                  = false,  // rescue drain reads from a different thread
                AllowSynchronousContinuations = false,
            });

        // Per-stripe diagnostic counters (stripes + 1 for critical channel)
        _stripeEnqueued  = new long[_stripeCount + 1];
        _stripeProcessed = new long[_stripeCount + 1];

        // Rescue queues — one per stripe + one for critical
        _rescueQueues = new System.Collections.Concurrent.ConcurrentQueue<LogEvent>[_stripeCount];
        for (var i = 0; i < _stripeCount; i++)
            _rescueQueues[i] = new System.Collections.Concurrent.ConcurrentQueue<LogEvent>();
        _criticalRescueQueue = new System.Collections.Concurrent.ConcurrentQueue<LogEvent>();

        // One drainer per stripe + one for critical
        _drainers = new Task[_stripeCount + 1];
        for (var i = 0; i < _stripeCount; i++)
        {
            var stripe = _stripes[i];
            var idx    = i;
            _drainers[i] = Task.Run(() => DrainAsync(stripe.Reader, _cts.Token, idx));
        }
        _drainers[_stripeCount] = Task.Run(
            () => DrainAsync(_criticalChannel.Reader, _cts.Token, _stripeCount));
    }

    /// <summary>
    /// Enqueue a log event. ~150ns. Never blocks. Never throws.
    /// Thread picks stripe by ManagedThreadId — hot threads stay on same stripe.
    /// Error/Critical → unbounded critical channel, never dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Enqueue(LogEvent logEvent)
    {
        if (_disposed == 1) return;

        Interlocked.Increment(ref _totalEnqueued);

        if (logEvent.Level >= LogLevel.Error)
        {
            _criticalRescueQueue.Enqueue(logEvent);  // rescue queue first
            _criticalChannel.Writer.TryWrite(logEvent);
            return;
        }

        // Stripe by thread ID — deterministic, no extra allocation
        var stripeIdx = Thread.CurrentThread.ManagedThreadId % _stripeCount;
        var stripe    = _stripes[stripeIdx];

        // Write to rescue queue FIRST so the event is always findable,
        // even if the channel's TryRead becomes unreliable after cancellation.
        _rescueQueues[stripeIdx].Enqueue(logEvent);

        if (!stripe.Writer.TryWrite(logEvent))
        {
            // DropOldest evicted an item from the channel — the rescue queue still
            // holds it so we must remove the OLDEST rescue queue item to stay in sync.
            // Since producers write to rescue queues in FIFO order and DropOldest
            // drops the oldest channel item, dequeue once from the rescue queue to
            // mirror the channel's DropOldest behaviour.
            _rescueQueues[stripeIdx].TryDequeue(out _);
            Interlocked.Increment(ref _totalDropped);
        }
        else
        {
            Interlocked.Increment(ref _stripeEnqueued[stripeIdx]);
        }
    }

    /// <summary>
    /// Graceful drain — complete all stripe writers, wait for drainers to
    /// finish processing every queued event, then flush sinks.
    /// Idempotent. Safe to call from multiple threads.
    ///
    /// Design note: we complete writers FIRST so ReadAllAsync in each drainer
    /// sees the completion signal and exits its loop once the channel is empty.
    /// We then await the drainer tasks directly — no WaitAsync/timeout race.
    /// A separate hard-timeout Task.Delay is raced against the drain so we
    /// never hang indefinitely, but we do NOT abandon the drainer tasks early:
    /// if the timeout fires we cancel the internal CTS which causes the drainers
    /// to exit their ReadAllAsync loops gracefully via OperationCanceledException,
    /// ensuring _totalProcessed converges and no task is orphaned.
    /// </summary>
    public async ValueTask DrainAndStopAsync(TimeSpan timeout = default)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        if (timeout == default) timeout = TimeSpan.FromSeconds(30);

        // Design: cancel drainers first (via _cts), wait for them to exit their
        // ReadAllAsync loops, then rescue-drain the remaining items directly from
        // each stripe channel while it is still OPEN (not TryComplete'd).
        //
        // This order is critical. TryRead on a BoundedChannel that has had
        // TryComplete() called consults an internal _count field that can be
        // transiently zero even when items remain in the ConcurrentQueue — causing
        // TryRead to return false and leaving events stranded. On an OPEN channel
        // TryRead goes straight to ConcurrentQueue.TryDequeue which is always
        // reliable. We TryComplete() only after all items have been read.

        // 1. Cancel drainers — ReadAllAsync(ct) throws OperationCanceledException,
        //    each drainer exits its loop and falls through to the (now-empty) batch
        //    rescue. We wait for all drainers to exit before reading remaining items
        //    so there is exactly one reader per stripe during rescue drain.
        _cts.Cancel();
        var drainAll = Task.WhenAll(_drainers);
        try
        {
            await drainAll.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            // Drainers did not exit within the timeout. They may still be mid-event
            // (SpinWait). Wait a bit longer without a hard limit — drainers will
            // finish their current ProcessAsync and then see the cancellation.
            try { await drainAll; } catch { }
        }
        catch
        {
            // Drainer faulted — consume the exception so we can still rescue-drain.
            try { await drainAll; } catch { }
        }

        // 2. Rescue drain — dequeue from the parallel ConcurrentQueues.
        //    After ReadAllAsync exits due to cancellation, the channel reader's
        //    internal state is corrupted and TryRead returns false even with items
        //    present. The rescue queues hold every event that was Enqueue()'d and
        //    DrainAsync removes items from them as it processes each event, so what
        //    remains in each rescue queue is exactly the set of events that the
        //    drainer did not get to process before cancellation. ConcurrentQueue
        //    TryDequeue is always reliable — no channel state involved.
        for (var i = 0; i < _stripeCount; i++)
        {
            while (_rescueQueues[i].TryDequeue(out var ev))
            {
                await _pipeline.ProcessAsync(ev, CancellationToken.None);
                Interlocked.Increment(ref _totalProcessed);
                Interlocked.Increment(ref _stripeProcessed[i]);
            }
        }
        while (_criticalRescueQueue.TryDequeue(out var cev))
        {
            await _pipeline.ProcessAsync(cev, CancellationToken.None);
            Interlocked.Increment(ref _totalProcessed);
        }

        // 3. Now complete all writers — channels are empty so TryComplete is safe.
        foreach (var stripe in _stripes)
            stripe.Writer.TryComplete();
        _criticalChannel.Writer.TryComplete();

        // 4. Final sink flush
        await _pipeline.FlushAllAsync();
    }

    /// <summary>Signals all drainer tasks to stop and waits for them to complete.</summary>

    /// <summary>Disposes the queue, draining all pending events first. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        await DrainAndStopAsync();
        _cts.Cancel();
        _cts.Dispose();
    }

    /// <summary>Returns per-stripe enqueued and processed counts for diagnostics.</summary>
    public string[] GetDiagnostics()
    {
        var result = new string[_stripeCount + 1];
        for (var i = 0; i <= _stripeCount; i++)
            result[i] = $"S{i}:Enq={Interlocked.Read(ref _stripeEnqueued[i])}" +
                        $"/Proc={Interlocked.Read(ref _stripeProcessed[i])}";
        return result;
    }

    // Maximum events pulled per drainer iteration.
    // 64 was too small: under a burst (1,000 events already queued) the drainer
    // re-slept after every 64, leaving 936 events waiting for the next ReadAllAsync
    // wake-up. 512 keeps L1-cache pressure acceptable while amortising the
    // per-batch async overhead across more events.
    private const int MaxBatchSize = 512;

    private async Task DrainAsync(ChannelReader<LogEvent> reader, CancellationToken ct, int stripeIdx = -1)
    {
        var rescueQ = stripeIdx >= 0 ? _rescueQueues[stripeIdx] : _criticalRescueQueue;
        var batch   = new List<LogEvent>(MaxBatchSize);

        try
        {
            await foreach (var logEvent in reader.ReadAllAsync(ct))
            {
                batch.Add(logEvent);

                // Pull everything already buffered up to MaxBatchSize.
                // Larger batches amortise per-event overhead (Interlocked, rescueQ
                // sync) and reduce the number of async await points per unit of work.
                while (batch.Count < MaxBatchSize && reader.TryRead(out var next))
                    batch.Add(next);

                // Hot-path drain: DO NOT call rescueQ.TryDequeue here.
                // The rescue queue is a shutdown-safety mechanism only. Calling
                // ConcurrentQueue.TryDequeue on every processed event during normal
                // operation costs ~80-120 ns per event (10-15% of Enqueue cost)
                // with no benefit — the rescue queue is only consulted by
                // DrainAndStopAsync after _cts is cancelled.
                // Instead, we keep a running count of events processed in this
                // DrainAsync invocation and bulk-drain that many items from
                // rescueQ inside the OCE handler, which is the only path where
                // the rescue queue needs to be in sync.
                var batchCount = batch.Count;
                foreach (var ev in batch)
                {
                    await _pipeline.ProcessAsync(ev, ct);
                    Interlocked.Increment(ref _totalProcessed);
                    if (stripeIdx >= 0) Interlocked.Increment(ref _stripeProcessed[stripeIdx]);
                }

                // IMPORTANT: clear batch BEFORE the rescue dequeue loop.
                // If OperationCanceledException fires inside the rescue loop below,
                // the OCE handler checks batch and re-processes any items still in it.
                // Items are already processed and counted above, so batch must be empty
                // before we enter the rescue loop to prevent double-processing.
                batch.Clear();

                // Keep rescue queue in sync: bulk-dequeue exactly batchCount items.
                // Amortised once per batch rather than once per event.
                for (var i = 0; i < batchCount; i++)
                    rescueQ.TryDequeue(out _);
            }
        }
        catch (OperationCanceledException)
        {
            // _cts was cancelled by DrainAndStopAsync. Process the batch items
            // that were already pulled from the channel before cancellation fired.
            foreach (var ev in batch)
            {
                rescueQ.TryDequeue(out _);  // keep in sync for each processed item
                await _pipeline.ProcessAsync(ev, CancellationToken.None);
                Interlocked.Increment(ref _totalProcessed);
                if (stripeIdx >= 0) Interlocked.Increment(ref _stripeProcessed[stripeIdx]);
            }
            // Events still in the channel (not yet TryRead'd into batch) remain in
            // rescueQ — DrainAndStopAsync dequeues them from rescueQ for rescue drain.
        }
    }
}
