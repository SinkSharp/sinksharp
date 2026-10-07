using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Pool;

/// <summary>
/// A LogEvent that returns itself to LogEventPool after all sinks finish.
/// Reset() clears heavy fields before returning so pooled slots don't
/// hold large strings/dictionaries across GC cycles.
/// </summary>
public sealed class PooledLogEvent : LogEvent
{
    private readonly LogEventPool _pool;

    /// <summary>Creates a pooled log event owned by the given pool.</summary>
    public PooledLogEvent(
        LogEventPool pool,
        LogLevel     level,
        string       messageTemplate,
        object?[]    properties,
        Exception?   exception,
        string?      category)
        : base(level, messageTemplate, properties, exception, category)
    {
        _pool = pool;
    }
    /// <summary>Reinitialises the event with new values before reuse.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Reset(
        LogLevel   level,
        string     messageTemplate,
        object?[]  properties,
        Exception? exception,
        string?    category)
        => Reinitialise(level, messageTemplate, properties, exception, category);

    /// <summary>
    /// Clear heavy references before returning to pool.
    /// This ensures pooled slots don't anchor large strings/dicts
    /// across GC cycles, preventing Gen1/Gen2 promotion.
    /// </summary>
    public void ReturnToPool()
    {
        // Clear heavy fields so pooled slot doesn't hold onto large allocations
        // The pool slot itself is long-lived (array in Gen2) but the objects
        // it referenced can now be collected by Gen0
        Properties.Clear();
        RenderedMessage = string.Empty;

        _pool.Return(this);
    }
}
