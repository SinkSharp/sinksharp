using System.Threading.Channels;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Pipeline;
using SinkSharp.Core.Pool;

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
    // Total configured capacity, gated via the single global occupancy
    // counter (see its field comment). Also used as each stripe's own
    // channel bound (see the constructor) so no stripe's channel can
    // independently evict before that gate would have rejected the write.
    private readonly int                  _capacity; // fixed at construction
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

    // Global atomic occupancy counter — the definitive source of truth for how
    // many events are currently in-flight across ALL stripes combined.
    // Incremented before writing to a stripe's channel; decremented when a
    // drainer finishes processing a dequeued event (or when the final
    // rescue-drain in DrainAndStopAsync reads it directly off the channel).
    // Used for drop detection instead of the channel's own Count (which throws
    // on some channel configurations and would have a TOCTOU race under
    // concurrent producers regardless).
    //
    // 2026-11-23: this used to be PER-STRIPE (long[_stripeCount]), each capped
    // at capacity/_stripeCount. That caps every stripe at an equal slice of
    // the budget regardless of how much traffic it actually gets — but each
    // real OS/pool thread is pinned to exactly one stripe for life (see
    // GetThreadStripe()), and under a burst of many short-lived producer
    // Tasks the .NET ThreadPool reuses a handful of already-warm threads
    // instead of growing one per logical producer. That can concentrate ALL
    // the load onto far fewer stripes than _stripeCount, so one hot stripe
    // hits its own 1/N-sized cap and starts dropping while the other,
    // never-touched stripes sit on most of the configured capacity, unused.
    // Confirmed via EndToEndDurabilityBenchmark: Producers=32 on a 16-stripe
    // queue used only 4-5 stripes in practice and dropped ~500-5,500 events
    // despite total configured capacity being nowhere near exhausted.
    // A single global counter (gating against the FULL capacity — see the
    // constructor, where each stripe's own channel is now also bounded at the
    // full capacity rather than capacity/_stripeCount, so the channel itself
    // never independently evicts before this gate would have rejected the
    // write) lets whichever stripe(s) actually receive the traffic use the
    // whole budget. Still one Interlocked op per Enqueue() — same cost class
    // as the per-stripe version, just one shared counter instead of N.
    private long _globalOccupancy;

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
    /// Total bounded capacity for non-critical (Info/Debug/Warn) events, shared
    /// across all stripes via a single global occupancy counter. Default: 50,000.
    /// The queue is striped across CPU cores for parallel draining, but capacity
    /// itself is NOT divided per stripe — whichever stripe(s) actually receive
    /// traffic can use the full budget, since a burst of many short-lived
    /// producer threads can concentrate load onto far fewer stripes than
    /// <c>stripeCount</c> (see the occupancy-counter field comment). A floor of
    /// 1,000 applies to the total — document this if you expose capacity to users.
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
        _capacity = Math.Max(capacity, 1_000);

        _stripes = new Channel<LogEvent>[_stripeCount];
        for (var i = 0; i < _stripeCount; i++)
        {
            // Bounded at the FULL capacity, not capacity/_stripeCount — the
            // global occupancy counter (see its field comment) is what
            // actually gates how many events are in flight across all
            // stripes combined. Each individual channel just needs to be
            // large enough that it never independently evicts (via its own
            // FullMode=DropOldest) before that gate would have rejected the
            // write; sizing it at the full capacity guarantees that no matter
            // how skewed traffic ends up across stripes. BoundedChannel<T>
            // doesn't pre-allocate an array of this size — it's backed by a
            // segmented queue that only grows as items actually arrive — so
            // this costs nothing extra on the common case where load IS
            // spread evenly across stripes.
            _stripes[i] = Channel.CreateBounded<LogEvent>(
                new BoundedChannelOptions(_capacity)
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

        // Per-stripe diagnostic counters (stripes + 1 for critical channel).
        // _globalOccupancy (the capacity gate) is a single shared field, not
        // per-stripe — see its own field comment.
        _stripeEnqueued  = new long[_stripeCount + 1];
        _stripeProcessed = new long[_stripeCount + 1];

        // One drainer per stripe + one for critical
        _drainers = new Task[_stripeCount + 1];
        for (var i = 0; i < _stripeCount; i++)
        {
            var stripe = _stripes[i];
            var idx    = i;
            _drainers[i] = Task.Run(() => DrainAsync(stripe.Reader, _cts.Token, idx));
        }
        // Critical drainer uses stripeIdx = -1 (the sentinel value).
        // DrainAsync interprets stripeIdx < 0 as "this is the critical drainer" and
        // skips _stripeProcessed[] updates (critical events are not stripe-counted —
        // they're never dropped, so occupancy tracking doesn't apply to them; Enqueue()
        // never touches _globalOccupancy for critical events either — see Enqueue()).
        // Passing _stripeCount here would cause IndexOutOfRangeException against
        // _stripeProcessed, which only has indices 0.._stripeCount-1.
        _drainers[_stripeCount] = Task.Run(
            () => DrainAsync(_criticalChannel.Reader, _cts.Token, stripeIdx: -1));
    }

    /// <summary>
    /// Enqueue a log event. Never blocks. Never throws.
    /// Each thread is assigned exactly one stripe on its first call to this
    /// queue instance (see GetThreadStripe()) and reuses it thereafter — this
    /// preserves emission order for that thread's own log calls.
    /// Error/Critical → unbounded critical channel, never dropped.
    ///
    /// 2026-11-22: this used to also mirror every event into a parallel
    /// ConcurrentQueue ("rescue queue") so DrainAndStopAsync could recover
    /// events still sitting in the channel after a cancelled drain loop,
    /// on the belief that TryRead could spuriously return false after
    /// cancellation/completion even with items present. That belief doesn't
    /// hold: BoundedChannelReader.TryRead takes the same lock writers use to
    /// mutate the internal queue and checks its actual emptiness directly —
    /// there's no separate counter to desync, and cancelling a read operation
    /// (ReadAllAsync/WaitToReadAsync) only aborts that pending wait, never
    /// touching items already buffered (confirmed against the BCL source:
    /// https://source.dot.net/System.Threading.Channels/System/Threading/Channels/BoundedChannel.cs.html).
    /// So a channel's own reader, called directly after the drainer task has
    /// exited (see DrainAndStopAsync step 2), recovers every remaining item
    /// exactly as reliably as a parallel mirror would — without paying a
    /// second write and a second set of atomics on every single Enqueue()
    /// call in normal operation, every day the process runs, for a safety
    /// net only ever consulted during the one shutdown window. Removed.
    /// This was confirmed as a real throughput problem, not just theoretical
    /// overhead: AsyncWrapperConcurrencyBenchmark on a 2-logical-core CI
    /// runner showed SinkSharp dropping 25% of its load at 32 concurrent
    /// producer threads (vs. Serilog.Sinks.Async's single, unmirrored queue
    /// dropping under 2% doing the identical work) — the extra per-event
    /// write was stealing cycles from the one drain loop that a 2-core box
    /// can't spare.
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
            _criticalChannel.Writer.TryWrite(logEvent);
            return;
        }

        // This thread's one assigned stripe — see GetThreadStripe().
        var stripeIdx = GetThreadStripe();
        var stripe    = _stripes[stripeIdx];

        // C1 fix: DropOldest drop detection via a single atomic GLOBAL occupancy
        // counter shared across all stripes (see _globalOccupancy's field comment
        // for why this is global rather than per-stripe as of 2026-11-23).
        //
        // With BoundedChannelFullMode.DropOldest, TryWrite() ALWAYS returns true —
        // it makes room by evicting the oldest channel item, so the return value is useless.
        //
        // We use _globalOccupancy, an Interlocked counter, as the definitive
        // measure of how many events are in-flight across ALL stripes combined.
        // The drainer decrements it when it finishes processing a dequeued event
        // (see DrainAsync).
        //
        // Protocol (all steps atomic):
        //   1. Increment occupancy and capture the NEW value (occupancyAfter).
        //   2. If occupancyAfter <= _capacity: there's still room in the overall
        //      budget — no stripe's channel will need to evict. Write to the
        //      channel, count enqueued.
        //   3. If occupancyAfter > _capacity: the overall budget is exhausted.
        //      Roll back occupancy, count as dropped, and return WITHOUT writing
        //      to the channel — whichever stripe this producer is on, since the
        //      stripe's own channel bound equals _capacity too (see the
        //      constructor), it would be this same write that triggers that
        //      stripe's own DropOldest eviction if we let it through.
        //
        // This is race-free: each producer atomically claims (or fails to claim) its
        // slot before touching the channel, so two concurrent producers near the boundary
        // can never both claim the same slot — regardless of which stripe(s) they're on.
        var occupancyAfter = Interlocked.Increment(ref _globalOccupancy);

        if (occupancyAfter > _capacity)
        {
            // Overflow — DropOldest would evict an older event if we wrote.
            // Roll back: the channel stays at capacity and the evicted slot stays gone.
            Interlocked.Decrement(ref _globalOccupancy);
            Interlocked.Increment(ref _totalDropped);

            // 2026-11-23: return the dropped event to the pool instead of letting
            // it fall on the floor as GC garbage. This matters most exactly when
            // it fires most: under the heavy concurrent load that causes drops in
            // the first place, LogEventPool.Rent() would otherwise be forced to
            // allocate a fresh instance for every dropped event instead of reusing
            // one — undermining the pool's whole reason for existing (keeping
            // allocations, and Gen2 promotion, down under load). Safe to return
            // here: this event was never written to the channel, so nothing else
            // holds a reference to it.
            if (logEvent is PooledLogEvent pooled) pooled.ReturnToPool();
            return; // do NOT write to the channel
        }

        // Normal path: slot claimed, write to the channel. One write, not two.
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
        // each stripe channel's own reader while it is still OPEN (not TryComplete'd).
        //
        // This is safe without any parallel mirror structure: BoundedChannelReader.
        // TryRead takes the same lock writers use and checks the queue's actual
        // contents, with no separate counter that could desync from it — and
        // cancelling the drainer's ReadAllAsync only aborts that pending wait, it
        // never touches items already sitting in the channel's buffer (verified
        // against the BCL source — see the comment on Enqueue() above). Awaiting
        // every drainer task below before this step means exactly one reader per
        // stripe ever touches that stripe's channel at a time, so there's no
        // concurrent-TryRead race either. We TryComplete() only after everything
        // has been read out, same ordering as before — just without the mirror.

        // 1. Cancel drainers — ReadAllAsync(ct) throws OperationCanceledException,
        //    each drainer exits its loop and falls through to its own in-flight-batch
        //    handling. We wait for all drainers to exit before reading remaining items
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

        // 2. Rescue drain — read directly from each stripe's own channel reader.
        //    Every drainer task has already exited (awaited above), so each
        //    channel has exactly zero readers right now; TryRead is then simply
        //    the channel draining itself of whatever the cancelled drainer never
        //    got to, with the same correctness guarantee normal operation relies
        //    on (see the comment above and on Enqueue()).
        for (var i = 0; i < _stripeCount; i++)
        {
            while (_stripes[i].Reader.TryRead(out var ev))
            {
                await _pipeline.ProcessAsync(ev, CancellationToken.None);
                Interlocked.Increment(ref _totalProcessed);
                Interlocked.Increment(ref _stripeProcessed[i]);
                Interlocked.Decrement(ref _globalOccupancy);
            }
        }
        while (_criticalChannel.Reader.TryRead(out var cev))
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
        var batch = new List<LogEvent>(MaxBatchSize);

        try
        {
            await foreach (var logEvent in reader.ReadAllAsync(ct))
            {
                batch.Add(logEvent);

                // Pull everything already buffered up to MaxBatchSize.
                // Larger batches amortise per-event overhead (Interlocked ops) and
                // reduce the number of async await points per unit of work.
                while (batch.Count < MaxBatchSize && reader.TryRead(out var next))
                    batch.Add(next);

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
                        if (stripeIdx >= 0)
                        {
                            Interlocked.Increment(ref _stripeProcessed[stripeIdx]);
                            Interlocked.Decrement(ref _globalOccupancy);
                        }
                    }
                }
                catch
                {
                    // Everything up to `dispatched` fully completed and was already
                    // counted/decremented above. Drop just those entries from `batch` —
                    // the item that was still in flight (and everything after it) stays
                    // in `batch`, so the outer OCE handler below retries it with
                    // CancellationToken.None and still delivers it, exactly once.
                    batch.RemoveRange(0, dispatched);
                    throw;
                }

                batch.Clear();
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
                await _pipeline.ProcessAsync(ev, CancellationToken.None);
                Interlocked.Increment(ref _totalProcessed);
                if (stripeIdx >= 0)
                {
                    Interlocked.Increment(ref _stripeProcessed[stripeIdx]);
                    Interlocked.Decrement(ref _globalOccupancy);
                }
            }
            // Events still sitting in the channel (never TryRead'd into batch) are
            // recovered directly from the channel's own reader by
            // DrainAndStopAsync's rescue-drain step below — see its comment for why
            // that's safe without this task (or any other reader) touching the
            // channel concurrently.
        }
    }
}
