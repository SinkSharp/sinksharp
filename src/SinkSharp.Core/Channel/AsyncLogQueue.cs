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
/// Each writer thread is assigned exactly one stripe, via round-robin on its
/// first call (see GetThreadStripe()) and cached thereafter — one stripe per
/// thread for the queue's lifetime. This is deliberate: a stripe's channel is
/// drained by exactly one task, so pinning a thread to a single stripe is
/// what gives SinkSharp its guarantee that one thread's own sequential log
/// calls reach sinks in emission order. (A multi-stripe-per-thread design was
/// tried to reduce capacity skew under bursts serviced by very few real
/// threads; it broke that ordering guarantee and was reverted — see
/// GetThreadStripe()'s own doc comment and the "Queue capacity &amp;
/// backpressure" section of the README for how to size QueueCapacity instead.)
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
    // IMPORTANT — each thread must map to exactly ONE stripe for its entire
    // lifetime against this queue instance. A single stripe's channel is
    // consumed by exactly one drainer task, so FIFO order within that channel
    // is the only thing that gives SinkSharp its implicit guarantee that one
    // thread's own sequential log calls reach sinks in the order they were
    // emitted. We tried spreading a single thread's writes across a small
    // rotating/least-occupied WINDOW of several stripes to reduce worst-case
    // concentration under heavy bursts — it measurably helped capacity
    // utilization, but it broke that ordering guarantee: two stripes are
    // drained by two independent, concurrently-running tasks with no
    // cross-stripe ordering, so a thread's own Warning could legitimately
    // reach a sink before its own earlier Information, depending on which
    // drainer happened to run first. That surfaced as a real test failure
    // (ConditionalEnricherTests — two sequential same-thread Log() calls
    // arriving at a CaptureSink out of order), and it's a correctness property
    // worth more than the capacity edge case: see the README's "Queue
    // capacity & backpressure" section for how to size QueueCapacity instead.
    //
    // Hashing Thread.CurrentThread.ManagedThreadId % N (the original approach)
    // already gives one-stripe-per-thread, but can skew badly: the .NET thread
    // pool grows gradually and reuses worker threads, so several distinct
    // threads can land on the same stripe purely by chance of their ID modulo
    // stripe count. Round-robin assignment below keeps one-stripe-per-thread
    // (preserving ordering) while fixing that collision skew: it can never
    // hand the same stripe to two different threads until every other stripe
    // has already been claimed once. Each thread's assignment for THIS queue
    // instance is computed once (one Interlocked.Increment) and cached in a
    // thread-local slot, so the steady-state cost after that first call is
    // just a field read — the same as reading ManagedThreadId was.
    private long _stripeRoundRobin = -1;
    [ThreadStatic] private static AsyncLogQueue? _tlsStripeOwner;
    [ThreadStatic] private static int _tlsStripeIdx;

    /// <summary>
    /// Returns this thread's assigned stripe index for THIS queue instance,
    /// assigning one via round-robin on first use and caching it thereafter.
    /// Deliberately one stripe per thread for the queue's lifetime — see the
    /// comment above for why spreading a single thread across several stripes
    /// was tried and reverted.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetThreadStripe()
    {
        if (ReferenceEquals(_tlsStripeOwner, this))
            return _tlsStripeIdx;

        var idx = (int)(Interlocked.Increment(ref _stripeRoundRobin) % _stripeCount);
        _tlsStripeOwner = this;
        _tlsStripeIdx   = idx;
        return idx;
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
    /// <summary>
    /// Total Info/Debug/Warn events dropped due to bounded-queue overflow.
    /// Error/Critical events are never counted here — they use a separate
    /// unbounded channel and are never dropped. A nonzero, growing value here
    /// means <c>QueueCapacity</c> is too tight for your actual peak burst —
    /// see <see cref="SinkSharpBuilder.QueueCapacity"/>. Wire this into your
    /// monitoring in production rather than discovering drops after the fact.
    /// </summary>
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

        // One stripe per logical CPU — diminishing returns beyond 16.
        //
        // Below 3 cores, striping is worse than useless: 2 stripes means 2
        // independent drain loops (plus a 3rd task for the Error/Critical
        // channel) competing with every producer thread for the SAME 1-2
        // cores that a single, unstriped drain loop would otherwise have
        // mostly to itself. Confirmed via AsyncWrapperConcurrencyBenchmark on
        // a 2-logical-core CI runner (2026-11-22): at ThreadCount=8/32,
        // SinkSharp's 2-stripe queue was ~1.3-1.7x SLOWER than
        // Serilog.Sinks.Async's single shared queue + single background
        // thread doing the exact same NullSink-equivalent work — the extra
        // drain-loop coordination (a second ReadAllAsync loop, a second set
        // of atomic occupancy counters, the per-thread stripe-assignment
        // bookkeeping in GetThreadStripe()) was pure overhead with zero
        // parallelism payoff on hardware that can't actually run two drain
        // loops concurrently anyway. Collapsing to a single stripe here
        // removes that overhead on exactly the small-container/constrained-VM
        // deployments this matters most for, without changing behavior at
        // all on anything with 3+ cores, where striping earns its keep (see
        // the Architecture reference's benchmark numbers at 4+ threads).
        _stripeCount       = Environment.ProcessorCount <= 2
            ? 1
            : Math.Min(Environment.ProcessorCount, 16);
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
    /// Each thread is assigned exactly one stripe on its first call to this
    /// queue instance (see GetThreadStripe()) and reuses it thereafter — this
    /// preserves emission order for that thread's own log calls.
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

        // This thread's one assigned stripe — see GetThreadStripe().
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
