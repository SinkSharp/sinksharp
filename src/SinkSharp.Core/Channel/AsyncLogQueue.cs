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
                    SingleReader                  = true,
                    SingleWriter                  = false,
                    AllowSynchronousContinuations = false,
                });
        }

        _criticalChannel = Channel.CreateUnbounded<LogEvent>(
            new UnboundedChannelOptions
            {
                SingleReader                  = true,
                AllowSynchronousContinuations = false,
            });

        // One drainer per stripe + one for critical
        _drainers = new Task[_stripeCount + 1];
        for (var i = 0; i < _stripeCount; i++)
        {
            var stripe = _stripes[i];
            _drainers[i] = Task.Run(() => DrainAsync(stripe.Reader, _cts.Token));
        }
        _drainers[_stripeCount] = Task.Run(
            () => DrainAsync(_criticalChannel.Reader, _cts.Token));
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
            _criticalChannel.Writer.TryWrite(logEvent);
            return;
        }

        // Stripe by thread ID — deterministic, no extra allocation
        var stripe = _stripes[
            Thread.CurrentThread.ManagedThreadId % _stripeCount];

        if (!stripe.Writer.TryWrite(logEvent))
            Interlocked.Increment(ref _totalDropped);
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

        // 1. Complete all writers — ReadAllAsync in each drainer will exit
        //    once the channel is empty and TryComplete() has been called.
        foreach (var stripe in _stripes)
            stripe.Writer.TryComplete();
        _criticalChannel.Writer.TryComplete();

        // 2. Wait for all drainers to finish, with a hard timeout.
        //    If the timeout fires, cancel the internal CTS so drainers exit
        //    their ReadAllAsync loops (OperationCanceledException is swallowed
        //    inside DrainAsync) rather than being abandoned mid-batch.
        var drainAll = Task.WhenAll(_drainers);
        if (await Task.WhenAny(drainAll, Task.Delay(timeout)) != drainAll)
        {
            // Timeout — signal drainers to stop, then wait for them to exit
            _cts.Cancel();
            try { await drainAll; } catch { /* drainers exited via cancellation */ }
        }

        // 3. Final sink flush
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

    private async Task DrainAsync(ChannelReader<LogEvent> reader, CancellationToken ct)
    {
        var batch = new List<LogEvent>(64);

        try
        {
            await foreach (var logEvent in reader.ReadAllAsync(ct))
            {
                batch.Add(logEvent);

                // Drain everything buffered before hitting the pipeline
                while (batch.Count < 64 && reader.TryRead(out var next))
                    batch.Add(next);

                foreach (var ev in batch)
                {
                    await _pipeline.ProcessAsync(ev, ct);
                    Interlocked.Increment(ref _totalProcessed);
                }
                batch.Clear();
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation from DrainAndStopAsync timeout — exit cleanly.
            // Any items still in the batch at this point are abandoned,
            // which is the correct behaviour under a hard timeout.
        }
    }
}
