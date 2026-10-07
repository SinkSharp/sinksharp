using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Pipeline;

namespace SinkSharp.Core.Pool;

/// <summary>
/// Fixed-slot array pool for LogEvent instances.
///
/// WHY NOT ConcurrentBag:
///   ConcurrentBag holds objects indefinitely. Under load, pooled events
///   survive Gen0 GC (referenced by bag) → promoted to Gen1 → Gen2.
///   This caused the Gen2 elevation we saw at 32 threads.
///
/// WHY ARRAY SLOTS:
///   Fixed array of object references, allocated once at startup.
///   The array itself lives in Gen2 from birth (large, long-lived).
///   But the LogEvent REFERENCES inside slots are cleared on Rent()
///   and set on Return(). A returned event sits in a slot briefly,
///   then gets rented again — short lifetime, dies in Gen0.
///
/// HOW IT WORKS:
///   - Fixed array of N slots (default: 2 × ProcessorCount)
///   - Each slot is either null (empty) or holds a recycled event
///   - Rent(): scan slots with Interlocked.CompareExchange to claim one
///   - Return(): scan for an empty slot to deposit the event
///   - If no slot available: allocate a new event (fallback, no pooling)
///   - Zero lock contention — pure CAS operations
/// </summary>
public sealed class LogEventPool
{
    private readonly PooledLogEvent?[] _slots;
    private readonly int _size;

    /// <summary>Shared global pool used by <see cref="SinkSharpLogger"/>.</summary>
    public static readonly LogEventPool Shared = new();

    /// <summary>Creates a pool with the given number of slots. Defaults to 2× CPU core count.</summary>
    /// <param name="size">Slot count. 0 = auto-size to ProcessorCount × 2, capped at 64.</param>
    public LogEventPool(int size = 0)
    {
        // 2 slots per CPU core — enough for typical concurrent load
        // without holding too many objects across GC cycles
        _size  = size > 0 ? size : Math.Min(Environment.ProcessorCount * 2, 64);
        _slots = new PooledLogEvent?[_size];
    }
    /// <summary>Rents a <see cref="PooledLogEvent"/> from the pool, or allocates a new one if empty.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledLogEvent Rent(
        LogLevel   level,
        string     messageTemplate,
        object?[]  properties,
        Exception? exception,
        string?    category)
    {
        // Scan slots for a pooled instance — CAS to claim atomically
        for (var i = 0; i < _size; i++)
        {
            var ev = _slots[i];
            if (ev is null) continue;

            // Atomically take the slot
            if (Interlocked.CompareExchange(ref _slots[i], null, ev) == ev)
            {
                ev.Reset(level, messageTemplate, properties, exception, category);
                return ev;
            }
        }

        // No pooled instance available — allocate fresh
        return new PooledLogEvent(
            this, level, messageTemplate, properties, exception, category);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Return(PooledLogEvent ev)
    {
        // Find an empty slot to deposit — CAS to avoid races
        for (var i = 0; i < _size; i++)
        {
            if (_slots[i] is not null) continue;

            // Deposit only if still empty
            if (Interlocked.CompareExchange(ref _slots[i], ev, null) is null)
                return;
        }
        // No empty slot — let this instance be GC'd naturally
        // (avoids holding too many across GC cycles)
    }
}
