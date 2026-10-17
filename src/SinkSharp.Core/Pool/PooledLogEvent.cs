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
    /// Ensures pooled slots don't anchor large strings across GC cycles.
    /// </summary>
    public void ReturnToPool()
    {
        // Properties.Clear() keeps the Dictionary instance alive but clears
        // all entries — Entry[] array is retained for next reuse, no re-allocation.
        Properties.Clear();
        RenderedMessage = string.Empty;
        _pool.Return(this);
    }
}
