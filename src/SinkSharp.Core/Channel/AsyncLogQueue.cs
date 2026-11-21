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
/// Writers are assigned a small rotating window of stripes on their first
/// call (see GetThreadStripe()), cached per-thread thereafter, and cycle
/// through that window on each subsequent call — no cross-thread
/// synchronization on the hot path, and no single stripe can absorb one
/// thread's entire volume the way a fixed one-stripe-per-thread assignment
/// could under a load burst serviced by very few real threads.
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
    private readonly int                      _perStripeCapacity; // fixed at construction
    private readonly CancellationTokenSource _cts = new();

    // Stripe assignment (per queue instance).
    //
    // Pure thread-affinity striping — whether by hashing ManagedThreadId (the
    // original approach) or by a simple one-stripe-per-thread round-robin (our
    // first attempt at this fix) — has a ceiling it can't get past: it can only
    // ever spread load across as many stripes as there are DISTINCT THREADS
    // actually calling Enqueue(). Under a sustained burst of long-running
    // synchronous producer work (not short, yielding calls), the .NET thread
    // pool grows slowly — roughly one new worker thread per ~500ms of sustained
    // starvation — so far fewer real threads than logical producers can end up
    // doing ALL the writing, each one grinding through several producers'
    // worth of volume sequentially. Pinning a thread like that to a single
    // stripe for its entire lifetime just moves the hot spot around; it was
    // never the actual fix.
    //
    // Instead, each thread is given a small rotating WINDOW of stripes
    // (StripesPerThread of them) rather than exactly one. The window's starting
    // point is still assigned round-robin per thread (so different threads'
    // windows start at different offsets), but each call from that thread
    // cycles to the next stripe within its window. That caps how much any one
    // real thread can dump onto a single stripe to roughly 1/StripesPerThread
    // of its total volume, without needing a cross-thread atomic on every call
    // — the per-call cycling is a purely thread-local counter.
    private const int StripesPerThread = 4;

    private long _stripeRoundRobin = -1;
    [ThreadStatic] private static AsyncLogQueue? _tlsStripeOwner;
    [ThreadStatic] private static int _tlsStripeWindowBase;
    [ThreadStatic] private static int _tlsStripeCallCounter;

    /// <summary>
    /// Returns the stripe index for this call, from this thread's assigned
    /// rotating window for THIS queue instance. The window's starting offset is
    /// assigned via round-robin on this thread's first call and cached
    /// thereafter; which stripe within the window is used then cycles on every
    /// call via a thread-local counter (no cross-thread synchronization).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetThreadStripe()
    {
        if (!ReferenceEquals(_tlsStripeOwner, this))
        {
            _tlsStripeWindowBase  = (int)(Interlocked.Increment(ref _stripeRoundRobin) % _stripeCount);
            _tlsStripeOwner       = this;
            _tlsStripeCallCounter = 0;
        }

        var window = Math.Min(StripesPerThread, _stripeCount);
        var offset = _tlsStripeCallCounter % window;
        _tlsStripeCallCounter++;
        return (_tlsStripeWindowBase + offset) % _stripeCount;
    }

    // Lifecycle state machine (C3 fix — coordinated shutdown).
    // Producers read this before writing; DrainAndStopAsync transitions through the states.
    // Using int + Interlocked instead of a lock so Enqueue() stays lock-free.
    //   0 = Accepting   — normal operation, Enqueue() writes events
    //   1 = Draining    — DrainAndStopAsync has started; Enqueue() still accepted briefly
    //                     while writers drain in-flight calls (set before _cts.Cancel)
    //   2 = Stopped     — writers TryComplete'd; Enqueue() silently drops with counter
    private const int StateAccepting = 0;
    private const int StateDraining  = 1;
    private const int StateStopped   = 2;
    private int _state; // guarded by Interlocked

    // Stats
    private long _totalEnqueued;
    private long _totalProcessed;
    private long _totalDropped;

    // Per-stripe diagnostics — tracks enqueued and processed per stripe
    private long[] _stripeEnqueued  = Array.Empty<long>();
    private long[] _stripeProcessed = Array.Empty<long>();

    // Per-stripe atomic occupancy counter — the definitive source of truth for
    // how many events are currently in-flight in the stripe's channel+rescue pair.
    // Incremented before writing to rescue queue; decremented when the drainer
    // dequeues from rescue. Used for drop detection instead of rescueQueue.Count
    // (which has a TOCTOU race under concurrent producers).
    private long[] _stripeOccupancy = Array.Empty<long>();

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

    /// <summary>Total events enqueued since this queue was created (includes dropped events).</summary>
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
    /// <param name="capacity">
    /// Total bounded-channel capacity for non-critical (Info/Debug/Warn) events. Default: 50,000.
    /// The queue is striped across CPU cores; each stripe gets approximately
    /// <c>capacity / stripeCount</c> slots with a minimum floor of 1,000 per stripe.
    /// The floor means very small configured values (less than stripeCount × 1,000)
    /// will result in a total capacity larger than specified — document this if you
    /// expose capacity to users.
    /// Error/Critical events go to an unbounded critical channel (never dropped).
    /// </param>
    public AsyncLogQueue(LogPipeline pipeline, int capacity = 50_000)
    {
        _pipeline    = pipeline;

        // One stripe per logical CPU — diminishing returns beyond 16
        _stripeCount       = Math.Min(Environment.ProcessorCount, 16);
        var perStripe      = Math.Max(capacity / _stripeCount, 1_000);
        _perStripeCapacity = perStripe; // stored for drop detection in Enqueue()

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
        _stripeOccupancy = new long[_stripeCount + 1];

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
        // Critical drainer uses stripeIdx = -1 (the sentinel value).
        // DrainAsync interprets stripeIdx < 0 as "use _criticalRescueQueue"
        // and skips _stripeProcessed[] update (critical events are not stripe-counted).
        // Passing _stripeCount here would cause IndexOutOfRangeException because
        // _rescueQueues only has indices 0.._stripeCount-1.
        _drainers[_stripeCount] = Task.Run(
            () => DrainAsync(_criticalChannel.Reader, _cts.Token, stripeIdx: -1));
    }

    /// <summary>
    /// Enqueue a log event. ~150ns. Never blocks. Never throws.
    /// Each thread is assigned a small rotating window of stripes on its first
    /// call to this queue instance (see GetThreadStripe()) and cycles through
    /// that window on each call — spreads one thread's own volume across a few
    /// stripes instead of pinning it to exactly one.
    /// Error/Critical → unbounded critical channel, never dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Enqueue(LogEvent logEvent)
    {
        // C3 fix: check coordinated state rather than a plain int flag.
        // StateStopped means TryComplete has been called — reject and count.
        // StateDraining still accepts so in-flight producers aren't silently lost
        // during the brief window between DrainAndStopAsync entry and TryComplete.
        if (Volatile.Read(ref _state) == StateStopped)
        {
            Interlocked.Increment(ref _totalDropped); // rejected-after-stop counts as dropped
            return;
        }

        Interlocked.Increment(ref _totalEnqueued);

        if (logEvent.Level >= LogLevel.Error)
        {
            _criticalRescueQueue.Enqueue(logEvent);  // rescue queue first
            _criticalChannel.Writer.TryWrite(logEvent);
            return;
        }

        // Stripe from this thread's rotating window — see GetThreadStripe().
        var stripeIdx = GetThreadStripe();
        var stripe    = _stripes[stripeIdx];

        // C1 fix: DropOldest drop detection via atomic per-stripe occupancy counter.
        //
        // With BoundedChannelFullMode.DropOldest, TryWrite() ALWAYS returns true —
        // it makes room by evicting the oldest channel item, so the return value is useless.
        //
        // We use _stripeOccupancy[stripeIdx], an Interlocked counter, as the definitive
        // measure of how many events are in-flight in this stripe.  The drainer decrements
        // it when it dequeues from the rescue queue.
        //
        // Protocol (all steps atomic):
        //   1. Increment occupancy and capture the NEW value (occupancyAfter).
        //   2. If occupancyAfter <= _perStripeCapacity: channel was not full —
        //      no DropOldest will fire.  Write to rescue queue + channel, count enqueued.
        //   3. If occupancyAfter > _perStripeCapacity: we overflow the channel.
        //      DropOldest WILL evict the oldest item on TryWrite.  Roll back occupancy,
        //      count as dropped, and return WITHOUT writing to rescue queue or channel.
        //
        // This is race-free: each producer atomically claims (or fails to claim) its
        // slot before touching the channel, so two concurrent producers near the boundary
        // can never both claim the same slot.
        var occupancyAfter = Interlocked.Increment(ref _stripeOccupancy[stripeIdx]);

        if (occupancyAfter > _perStripeCapacity)
        {
            // Overflow — DropOldest would evict an older event if we wrote.
            // Roll back: the channel stays at capacity and the evicted slot stays gone.
            Interlocked.Decrement(ref _stripeOccupancy[stripeIdx]);
            Interlocked.Increment(ref _totalDropped);
            return; // do NOT write to rescue queue or channel
        }

        // Normal path: slot claimed, write to rescue queue then channel.
        _rescueQueues[stripeIdx].Enqueue(logEvent);
        stripe.Writer.TryWrite(logEvent); // always returns true with DropOldest (we're within capacity)
        Interlocked.Increment(ref _stripeEnqueued[stripeIdx]);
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
        // C3 fix: transition to Draining first (still accepts in-flight producers),
        // then to Stopped after writers are completed.
        // If already Draining or Stopped, another caller got here first — idempotent exit.
        if (Interlocked.CompareExchange(ref _state, StateDraining, StateAccepting) != StateAccepting)
            return;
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

        // 3. Transition to Stopped and complete all writers.
        // After this point Enqueue() counts new arrivals as dropped (rejected-after-stop).
        // Channels are empty at this point (rescue drain consumed everything), so
        // TryComplete is safe — no items are stranded.
        Interlocked.Exchange(ref _state, StateStopped);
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
        // DrainAndStopAsync is already idempotent via the state machine.
        await DrainAndStopAsync();
        // _cts may already be cancelled (DrainAndStopAsync cancels it), but
        // Dispose is safe to call multiple times on CancellationTokenSource.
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
                var dispatched = 0;
                try
                {
                    foreach (var ev in batch)
                    {
                        await _pipeline.ProcessAsync(ev, ct);

                        // Count this item as dispatched only AFTER it fully completes —
                        // not before awaiting it. If cancellation aborts THIS event's own
                        // ProcessAsync call (the item currently in flight when shutdown hits),
                        // it must NOT be counted here: it never finished, so it has to stay in
                        // `batch` and be retried by the OCE handler below, or it would be lost
                        // outright. Only events that fully completed before the one that threw
                        // are excluded from that replay — that's what stops an already-finished
                        // fast sink (e.g. console) from firing a second time for THOSE events,
                        // without ever dropping the event that was genuinely still in progress.
                        dispatched++;
                        Interlocked.Increment(ref _totalProcessed);
                        if (stripeIdx >= 0) Interlocked.Increment(ref _stripeProcessed[stripeIdx]);
                    }
                }
                catch
                {
                    // Sync the rescue queue for everything that fully completed, then drop
                    // just those entries from `batch` — the item that was still in flight (and
                    // everything after it) stays in `batch` and in rescueQ, so the outer OCE
                    // handler below retries it with CancellationToken.None and still delivers it.
                    for (var i = 0; i < dispatched; i++)
                    {
                        rescueQ.TryDequeue(out _);
                        if (stripeIdx >= 0) Interlocked.Decrement(ref _stripeOccupancy[stripeIdx]);
                    }
                    batch.RemoveRange(0, dispatched);
                    throw;
                }

                // IMPORTANT: clear batch BEFORE the rescue dequeue loop.
                // If OperationCanceledException fires inside the rescue loop below,
                // the OCE handler checks batch and re-processes any items still in it.
                // Items are already processed and counted above, so batch must be empty
                // before we enter the rescue loop to prevent double-processing.
                batch.Clear();

                // Keep rescue queue in sync: bulk-dequeue exactly batchCount items.
                // Amortised once per batch rather than once per event.
                // Also decrement _stripeOccupancy so Enqueue() drop detection stays accurate.
                for (var i = 0; i < batchCount; i++)
                {
                    rescueQ.TryDequeue(out _);
                    if (stripeIdx >= 0) Interlocked.Decrement(ref _stripeOccupancy[stripeIdx]);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // _cts was cancelled by DrainAndStopAsync — this is the expected, normal
            // shutdown path. BenchmarkDotNet's ThreadingDiagnoser will show
            // "// Exceptions: 1" per iteration for this; it counts all thrown exceptions
            // including caught ones.  This is NOT an error — it is the designed signal
            // for the drainer to exit its ReadAllAsync loop and hand off to the rescue drain.
            //
            // Process the batch items already pulled from the channel before cancellation fired.
            foreach (var ev in batch)
            {
                rescueQ.TryDequeue(out _);  // keep in sync for each processed item
                if (stripeIdx >= 0) Interlocked.Decrement(ref _stripeOccupancy[stripeIdx]);
                await _pipeline.ProcessAsync(ev, CancellationToken.None);
                Interlocked.Increment(ref _totalProcessed);
                if (stripeIdx >= 0) Interlocked.Increment(ref _stripeProcessed[stripeIdx]);
            }
            // Events still in the channel (not yet TryRead'd into batch) remain in
            // rescueQ — DrainAndStopAsync dequeues them from rescueQ for rescue drain.
        }
    }
}
