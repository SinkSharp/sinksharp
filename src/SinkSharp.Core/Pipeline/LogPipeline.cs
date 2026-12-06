using Microsoft.Extensions.Logging;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pool;

namespace SinkSharp.Core.Pipeline;

/// <summary>
/// Orchestrates the full pipeline on the background drainer thread:
///   1. Enrich   — add properties (correlation, env, PII mask)
///   2. Format   — render message template (uses cached tokens)
///   3. PII mask — mask rendered message
///   4. Route    — fan out to sinks whose per-sink minimum level is satisfied
///   5. Pool     — return PooledLogEvent to pool after all sinks done
/// </summary>
public sealed class LogPipeline
{
    private readonly List<IEnricher>              _enrichers;
    private readonly List<Func<LogEvent, bool>?>? _enricherGuards; // parallel to _enrichers; null entry = always run (#8)
    private readonly List<ISink>                  _sinks;
    private readonly LogLevel[]                   _sinkLevels;     // parallel to _sinks; LogLevel.None = no guard
    private readonly IFormatter                   _formatter;
    private readonly bool                         _hasPiiMasking;

    // NOTE: _taskBuffer was removed (v1.0.8).
    // It was a shared instance field used to fan out events to multiple sinks concurrently.
    // Because multiple drainer Tasks share one LogPipeline, two drainers could overwrite each
    // other's task slots in the same array — a silent data race that caused wrong exceptions
    // to propagate and pool-returns to fire while a sink was still holding the event.
    // Fix: tasks are now allocated per ProcessAsync invocation via ArrayPool<Task> — zero
    // shared mutable state between concurrent callers.

    // Volatile count — written once at startup by RegisterEnricher, read every event on drainer thread.
    // No lock needed on the read path: list is append-only at startup, never mutated during logging.
    // volatile ensures drainer thread sees the latest count without a memory barrier on every read.
    private volatile int _enricherCount;

    /// <summary>Creates a log pipeline with the specified enrichers, sinks, and formatter.</summary>
    public LogPipeline(
        LogLevel               minimumLevel,
        IEnumerable<IEnricher> enrichers,
        IEnumerable<ISink>     sinks,
        IFormatter             formatter)
        : this(minimumLevel, enrichers, sinks, sinkLevels: null, formatter, enricherGuards: null)
    { }

    /// <summary>
    /// Creates a log pipeline with per-sink minimum levels and optional conditional enrichers.
    /// <paramref name="sinkLevels"/> is parallel to <paramref name="sinks"/>.
    /// <paramref name="enricherGuards"/> is parallel to <paramref name="enrichers"/>; null entry = always run.
    /// </summary>
    public LogPipeline(
        LogLevel                       minimumLevel,
        IEnumerable<IEnricher>         enrichers,
        IEnumerable<ISink>             sinks,
        LogLevel[]?                    sinkLevels,
        IFormatter                     formatter,
        List<Func<LogEvent, bool>?>?   enricherGuards = null)
    {
        _enrichers      = enrichers.ToList();
        _enricherGuards = enricherGuards;
        _sinks          = sinks.ToList();
        _formatter      = formatter;
        _hasPiiMasking  = _enrichers.Any(e => e is PiiMaskingEnricher);
        _enricherCount  = _enrichers.Count;

        // Build the per-sink level guard array (LogLevel.None = pass-through).
        _sinkLevels = new LogLevel[_sinks.Count];
        if (sinkLevels is not null)
        {
            for (var i = 0; i < _sinks.Count && i < sinkLevels.Length; i++)
                _sinkLevels[i] = sinkLevels[i];
        }

    }

    /// <summary>Runs the full pipeline: enrich → format → fan-out to all eligible sinks.</summary>
    /// <remarks>
    /// Exception safety guarantees (v1.0.8):
    ///   • A sink that throws does NOT kill the drainer stripe — the exception is caught
    ///     per-event, recorded to <see cref="SinkFailureCount"/>, and draining continues.
    ///   • The pooled event is always returned in a finally block — no pool leak on failure.
    ///   • Multi-sink fan-out uses ArrayPool&lt;Task&gt; allocated per-call, not a shared field,
    ///     so concurrent drainer stripes cannot overwrite each other's task slots.
    ///   • (2026-11-23, revised 2026-12-03) This method never lets a sink's
    ///     OperationCanceledException propagate out of ProcessAsync — always caught
    ///     and handled right here. This matters because the pool-return above is
    ///     unconditional and runs in `finally`: if OCE ever did propagate, the caller
    ///     could observe "this event never finished" and reprocess the same pooled
    ///     LogEvent after it had already been handed back to the pool and possibly
    ///     re-rented by a producer — a real concurrent-mutation race on the event's
    ///     Properties dictionary (see the comment in the single-sink branch below for
    ///     the full story).
    ///   • (2026-12-03) Whether a cancelled sink is RETRIED depends on whether it had
    ///     started any real work, AND — if it had — on what that specific sink declares
    ///     via <see cref="ISink.SupportsSafeShutdownRetry"/>. A sink whose EmitAsync
    ///     threw OperationCanceledException before returning a task never did anything,
    ///     so it's always retried with CancellationToken.None; this case cannot create
    ///     a duplicate for any sink. A sink whose task had already been obtained and was
    ///     genuinely in flight when cancellation hit is retried only if it opted in via
    ///     SupportsSafeShutdownRetry (the default — true — which matters for a sink like
    ///     the test suite's DelayThenRecordSink, whose own write commits strictly after
    ///     its cancellable await, so a cancelled attempt there provably never committed:
    ///     retrying is how this pipeline has always avoided losing events at shutdown,
    ///     and still does for every sink that doesn't say otherwise). A sink that opts
    ///     out (SinkSharp.Sinks.Kafka.KafkaLogSink does) is NOT retried in that case: its
    ///     underlying send may already have committed before cancellation was observed —
    ///     a Kafka produce already handed to librdkafka keeps sending regardless of local
    ///     .NET cancellation — so a blind retry would risk a genuine duplicate. This
    ///     distinction was found the hard way: a one-size-fits-all "always retry" policy
    ///     caused one real Kafka event to be produced twice when DrainAndStopAsync()
    ///     cancelled a produce still stalled on idempotence-PID negotiation; the obvious
    ///     opposite fix ("never retry an in-flight cancellation") then broke this
    ///     project's own existing shutdown-durability tests, which depend on exactly the
    ///     retry that's safe for an in-memory sink. Neither blanket policy is correct;
    ///     only the sink itself knows which one applies to it. A sink that declines the
    ///     retry has its event recorded as a sink failure with an "unconfirmed, not
    ///     necessarily lost or duplicated" outcome — the honest answer when delivery
    ///     truly cannot be confirmed either way.
    /// </remarks>
    public async ValueTask ProcessAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        // 2026-11-23: if cancellation already fired before this call even started
        // (the common case for every event AFTER the first one in a batch that's
        // being drained post-shutdown — AsyncLogQueue.DrainAsync passes the same
        // `ct` to every item in a batch, and once it's cancelled it stays
        // cancelled for the rest of that batch), fall straight through to
        // CancellationToken.None instead of calling the sink with an
        // already-cancelled token. Without this, the single/multi-sink retry
        // logic below (added to fix the LogEvent pool-corruption race — see the
        // remarks above) ends up throwing-and-catching an OperationCanceledException
        // for EVERY remaining event in the batch, one by one, instead of the single
        // exception the old code threw to short-circuit the whole batch at once.
        // Measured: this turned a handful of expected shutdown exceptions into
        // one per event (thousands) on EndToEndDurabilityBenchmark's SpinWait
        // cases. This check only skips the already-decided case; an event that's
        // genuinely in flight when cancellation first fires still goes through
        // the real try/catch retry path below, because `ct` hasn't been flipped
        // yet at the moment that call started.
        if (ct.IsCancellationRequested) ct = CancellationToken.None;

        try
        {
            // 1. Enrich — respects per-enricher conditional guard.
            // _enricherCount is volatile: written once at startup, read lock-free here.
            var bag = new PropertyBag(logEvent);
            var enricherCount = _enricherCount;
            for (var i = 0; i < enricherCount; i++)
            {
                var guard = _enricherGuards?[i];
                if (guard is null || guard(logEvent))
                    _enrichers[i].Enrich(logEvent, bag);
            }

            // 2. Format — uses cached tokens, zero parse cost.
            logEvent.RenderedMessage = _formatter.Format(logEvent);

            // 3. Mask rendered message (catches PII in template literals).
            if (_hasPiiMasking && logEvent.RenderedMessage.Length > 0)
                logEvent.RenderedMessage = PiiMaskingEnricher.Mask(logEvent.RenderedMessage);

            // 4. Route to sinks — respect per-sink minimum level.
            // LogLevel.None (6) is the sentinel for "no guard" — always pass through.
            switch (_sinks.Count)
            {
                case 0:
                    break;

                case 1:
                    if (Passes(logEvent.Level, _sinkLevels[0]))
                    {
                        // Split "call EmitAsync" from "await its result" so we can tell apart two
                        // very different cancellation cases (see the multi-sink branch below for
                        // the full explanation): cancelled before the sink did any real work
                        // (safe to retry) vs. cancelled while the sink's own operation was
                        // genuinely in flight (NOT safe to retry — see remarks above ProcessAsync).
                        ValueTask vt;
                        try
                        {
                            vt = _sinks[0].EmitAsync(logEvent, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            // 2026-11-23: do NOT let this propagate out of ProcessAsync.
                            // ProcessAsync's own outer `finally` unconditionally returns
                            // `logEvent` to LogEventPool (that's what stops a pool leak when
                            // a sink throws) — and `finally` runs before any exception reaches
                            // our caller. If we rethrow here, AsyncLogQueue.DrainAsync's
                            // OperationCanceledException handler sees this event as "never
                            // finished" and calls ProcessAsync again on the SAME pooled
                            // instance — but it has already been handed back to the pool by
                            // the finally above by that point, so a producer thread can already
                            // be Rent()-ing and Reinitialise()-ing it for a brand-new log call
                            // while this stale retry is still reading/writing its Properties
                            // dictionary. That's a genuine concurrent-mutation race (observed as
                            // "Operations that change non-concurrent collections must have
                            // exclusive access" inside LogEvent.ExtractFromTokens). Retrying
                            // right here, inside the same ProcessAsync call — exactly like the
                            // multi-sink branch below already does — keeps the retry inside this
                            // one call's lifetime, so the finally's pool-return only ever fires
                            // once, after the event is genuinely done with.
                            //
                            // This specific catch only fires when EmitAsync threw before
                            // returning a ValueTask at all — i.e. the sink never started any
                            // real work, so retrying it cannot create a duplicate.
                            try   { await _sinks[0].EmitAsync(logEvent, CancellationToken.None); }
                            catch (Exception ex) { OnSinkFailure(_sinks[0], ex); }
                            break;
                        }
                        catch (Exception ex) { OnSinkFailure(_sinks[0], ex); break; }

                        try
                        {
                            await vt;
                        }
                        catch (OperationCanceledException)
                        {
                            // The sink's own work had already started and was genuinely in
                            // flight when shutdown cancelled it. Whether retrying is safe here
                            // depends entirely on this specific sink's own shape — see the long
                            // remarks on ISink.SupportsSafeShutdownRetry — so we defer to it
                            // rather than picking one answer for every sink.
                            if (_sinks[0].SupportsSafeShutdownRetry)
                            {
                                try   { await _sinks[0].EmitAsync(logEvent, CancellationToken.None); }
                                catch (Exception ex) { OnSinkFailure(_sinks[0], ex); }
                            }
                            else
                            {
                                OnSinkFailure(_sinks[0], new OperationCanceledException(
                                    $"'{_sinks[0].Name}' was already in flight when shutdown cancelled " +
                                    "it. Not retried — delivery for this event is unconfirmed, not " +
                                    "necessarily lost or duplicated."));
                            }
                        }
                        catch (Exception ex) { OnSinkFailure(_sinks[0], ex); }
                    }
                    break;

                default:
                    // Allocate task array from the pool per-invocation — NOT a shared field.
                    // Sharing a Task[] across concurrent drainer stripes would cause one drainer
                    // to overwrite another's slots, leading to wrong awaits and pool-use-after-free.
                    //
                    // Per-sink cancellation tracking (closes a real duplicate-delivery gap found
                    // during pre-release hardening): an earlier draft of this fix awaited every
                    // fired sink task together via Task.WhenAll and let a single
                    // OperationCanceledException from a still-slow sink (e.g. a webhook HTTP
                    // call) abort the WHOLE event, which the caller
                    // (AsyncLogQueue.DrainAsync) then retried from scratch with CancellationToken.None.
                    // A fast sink (e.g. the console sink) already runs synchronously the moment its
                    // EmitAsync is CALLED — before any await — so it had already fired once by the
                    // time cancellation hit the slow sink, and the scratch retry fired it a SECOND
                    // time. Awaiting each sink's task individually here means a cancelled slow sink
                    // no longer drags an already-completed fast sink into the retry: only the sink
                    // indices that genuinely did not finish are collected into `pendingRetry` and
                    // re-invoked below with CancellationToken.None — never the ones that already ran.
                    var rentedTasks     = System.Buffers.ArrayPool<Task>.Shared.Rent(_sinks.Count);
                    var rentedSinkIndex = System.Buffers.ArrayPool<int>.Shared.Rent(_sinks.Count);
                    var taskCount       = 0;
                    // Sinks safe to retry with CancellationToken.None: ones whose EmitAsync threw
                    // OperationCanceledException *before* returning a task (never started any
                    // real work — always safe) plus ones that were genuinely in flight when
                    // cancelled AND declared SupportsSafeShutdownRetry (see the remarks on that
                    // property, and the await loop below, for why the two cases are kept apart).
                    List<int>? neverStarted      = null;
                    List<int>? safeToRetryInFlight = null;
                    try
                    {
                        for (var i = 0; i < _sinks.Count; i++)
                        {
                            if (!Passes(logEvent.Level, _sinkLevels[i])) continue;
                            try
                            {
                                rentedSinkIndex[taskCount] = i;
                                rentedTasks[taskCount++]   = _sinks[i].EmitAsync(logEvent, ct).AsTask();
                            }
                            catch (OperationCanceledException)
                            {
                                // Cancelled before EmitAsync even returned a task — it never ran.
                                // Record it for retry and keep firing the REST of the sinks instead
                                // of aborting the whole fan-out (the old `throw;` here meant sinks
                                // later in the list never got a chance to fire at all).
                                (neverStarted ??= new()).Add(i);
                            }
                            catch (Exception ex) { OnSinkFailure(_sinks[i], ex); }
                        }

                        // Await each fired task individually — not Task.WhenAll — so one sink's
                        // cancellation doesn't prevent us from recording that OTHER sinks already
                        // completed. All tasks were already started above, so this sequencing only
                        // affects the order we observe completions in, not how concurrently they run.
                        for (var t = 0; t < taskCount; t++)
                        {
                            try
                            {
                                await rentedTasks[t];
                            }
                            catch (OperationCanceledException)
                            {
                                // Unlike the "never started" case above, this sink's own task had
                                // already been obtained and was genuinely in flight — whether a
                                // retry is safe now depends entirely on THIS sink's own shape, not
                                // on a one-size-fits-all pipeline policy (see the long remarks on
                                // ISink.SupportsSafeShutdownRetry for why: a sink whose side
                                // effect commits strictly after its cancellable await, like an
                                // in-memory test sink, provably never committed anything if
                                // cancelled there, so retrying is safe and is how this pipeline
                                // has always avoided losing events at shutdown; a sink whose side
                                // effect commits before or during — a network client that already
                                // handed its request to its own transport, e.g. a Kafka produce
                                // already queued with librdkafka, which keeps sending regardless
                                // of local .NET cancellation — may have already delivered, so
                                // retrying it risks a genuine duplicate).
                                var idx = rentedSinkIndex[t];
                                if (_sinks[idx].SupportsSafeShutdownRetry)
                                {
                                    (safeToRetryInFlight ??= new()).Add(idx);
                                }
                                else
                                {
                                    OnSinkFailure(_sinks[idx], new OperationCanceledException(
                                        $"'{_sinks[idx].Name}' was already in flight when shutdown " +
                                        "cancelled it. Not retried — delivery for this event is " +
                                        "unconfirmed, not necessarily lost or duplicated."));
                                }
                            }
                            catch (Exception ex)
                            {
                                OnSinkFailure(_sinks[rentedSinkIndex[t]], ex);
                            }
                        }

                        // Retry sinks that never started any work (always safe), plus sinks that
                        // were genuinely in flight but explicitly declared retrying safe, with
                        // CancellationToken.None so this retry itself can't be cancelled. A sink
                        // that was in flight and did NOT declare itself safe to retry is never
                        // invoked again — see the catch block above.
                        if (neverStarted is not null)
                        {
                            foreach (var i in neverStarted)
                            {
                                try   { await _sinks[i].EmitAsync(logEvent, CancellationToken.None); }
                                catch (Exception ex) { OnSinkFailure(_sinks[i], ex); }
                            }
                        }
                        if (safeToRetryInFlight is not null)
                        {
                            foreach (var i in safeToRetryInFlight)
                            {
                                try   { await _sinks[i].EmitAsync(logEvent, CancellationToken.None); }
                                catch (Exception ex) { OnSinkFailure(_sinks[i], ex); }
                            }
                        }
                    }
                    finally
                    {
                        // Clear rented slots to avoid Task reference retention, then return.
                        for (var i = 0; i < taskCount; i++) rentedTasks[i] = null!;
                        System.Buffers.ArrayPool<Task>.Shared.Return(rentedTasks);
                        System.Buffers.ArrayPool<int>.Shared.Return(rentedSinkIndex);
                    }
                    break;
            }
        }
        finally
        {
            // 5. Always return to pool — even if a sink threw.
            // Placed in finally so a sink exception never leaks the pooled event.
            // All sink tasks have completed (or been caught) by this point, so the event
            // is no longer referenced by any in-flight async operation.
            if (logEvent is PooledLogEvent pooled)
                pooled.ReturnToPool();
        }
    }

    /// <summary>
    /// Total sink exceptions caught during event processing since startup.
    /// A non-zero value indicates one or more sinks are misbehaving.
    /// Draining continues after each failure — the stripe is never killed by a single bad sink.
    /// </summary>
    public long SinkFailureCount => System.Threading.Interlocked.Read(ref _sinkFailureCount);
    private long _sinkFailureCount;

    private void OnSinkFailure(ISink? sink, Exception ex)
    {
        System.Threading.Interlocked.Increment(ref _sinkFailureCount);
        // Write to stderr — we cannot log to ourselves, and we must not throw.
        // Callers can poll SinkFailureCount and expose it via health checks or metrics.
        try
        {
            Console.Error.WriteLine(
                $"[SinkSharp] Sink '{sink?.Name ?? "unknown"}' threw during EmitAsync: {ex.GetType().Name}: {ex.Message}");
        }
        catch { /* stderr write failed — swallow, never throw from pipeline */ }
    }

    /// <summary>
    /// Adds an enricher to the pipeline after construction.
    /// Thread-safe — uses a lock so drainer thread never sees a partial list.
    /// For HTTP context enrichers (RequestId, ElapsedMs, RequestPath, UserContext)
    /// use <see cref="RegisterHttpContextEnricher"/> instead — those must capture
    /// on the caller thread, not the drainer thread.
    /// </summary>
    public void RegisterEnricher(IEnricher enricher, Func<LogEvent, bool>? when = null)
    {
        // Lock only on write — startup only, never called during logging.
        // After adding, update the volatile count so the drainer thread sees the new enricher
        // on its next event without needing a lock on its read path.
        lock (_enrichers)
        {
            _enrichers.Add(enricher);
            if (_enricherGuards is not null)
                _enricherGuards.Add(when);
            _enricherCount = _enrichers.Count; // volatile write — drainer sees it immediately
        }
    }

    /// <summary>
    /// Registers a caller-thread capture for HTTP context values (RequestId, ElapsedMs,
    /// RequestPath, UserContext etc.). The <paramref name="capture"/> delegate runs on
    /// the HTTP request thread inside <c>BuildEvent</c> — before the event is enqueued —
    /// so it can safely read <c>IHttpContextAccessor.HttpContext</c> which uses AsyncLocal
    /// and is null on the background drainer thread.
    /// The accessor is closed over in the lambda; Core has no HTTP dependency.
    /// </summary>
    public static void RegisterHttpContextEnricher(Action<LogEvent> capture)
        => SinkSharpLogger.RegisterCallerCapture(capture);

    /// <summary>
    /// Returns true if <paramref name="eventLevel"/> satisfies the per-sink guard.
    /// <see cref="LogLevel.None"/> is the sentinel for "no guard" — always passes.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool Passes(LogLevel eventLevel, LogLevel sinkLevel)
        => sinkLevel == LogLevel.None || eventLevel >= sinkLevel;

    /// <summary>Flushes all sinks, ensuring any buffered data is written.</summary>
    public async ValueTask FlushAllAsync(CancellationToken ct = default)
    {
        foreach (var sink in _sinks)
            await sink.FlushAsync(ct);
    }
}
