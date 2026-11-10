using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Sampling;

/// <summary>
/// Determines whether a log event should be sampled (kept) or dropped before enqueue.
/// Sampling is evaluated in <see cref="SinkSharpLogger.IsEnabled"/> — dropped events
/// allocate nothing. <see cref="LogLevel.Warning"/>, <see cref="LogLevel.Error"/>,
/// and <see cref="LogLevel.Critical"/> are never sampled — they always pass through.
/// </summary>
public interface ISampler
{
    /// <summary>
    /// Returns <c>true</c> if the event should be kept, <c>false</c> if it should be dropped.
    /// Called on the caller thread inside <c>IsEnabled()</c> — must be thread-safe and very fast.
    /// Warning / Error / Critical levels are never passed to this method; they always pass through.
    /// </summary>
    bool ShouldSample(LogLevel level, string category);
}
