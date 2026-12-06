using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Abstractions;

/// <summary>Writes formatted log events to a destination (file, console, network, etc.).</summary>
public interface ISink
{
    /// <summary>Display name of this sink, used in diagnostics.</summary>
    string Name { get; }

    /// <summary>Writes a single log event to this sink's destination.</summary>
    /// <param name="logEvent">The event to write.</param>
    /// <param name="ct">Cancellation token.</param>
    ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default);

    /// <summary>Flushes any buffered data to the underlying destination.</summary>
    /// <param name="ct">Cancellation token.</param>
    ValueTask FlushAsync(CancellationToken ct = default);

    /// <summary>
    /// Whether it's safe for <see cref="SinkSharp.Core.Pipeline.LogPipeline"/> to call
    /// <see cref="EmitAsync"/> a second time, with a non-cancellable token, after a first call
    /// was cancelled while genuinely in flight (its
    /// <see cref="System.Threading.Tasks.ValueTask"/> had already been obtained and was awaited,
    /// not merely rejected synchronously before starting) — the situation
    /// <see cref="SinkSharp.Core.Queue.AsyncLogQueue.DrainAndStopAsync"/> can create by
    /// cancelling in-flight calls at shutdown.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Defaults to <c>true</c> — the pipeline's long-standing behavior, which existing sinks
    /// (including third-party ones compiled against an older version of this interface) keep
    /// without any change. <c>true</c> is correct whenever this sink's real side effect commits
    /// strictly <i>after</i> the point where it observes cancellation: a cancelled attempt then
    /// provably never committed anything, so retrying cannot create a duplicate. Most sinks —
    /// anything in-memory, anything that checks <c>ct</c> before doing real work, anything
    /// whose own write is itself atomic and cancellable — are like this.
    /// </para>
    /// <para>
    /// Override to <c>false</c> when <see cref="EmitAsync"/> hands its work off to something
    /// that keeps going regardless of whether the local .NET <c>Task</c> is still being awaited
    /// — a network client that queues a request with its own transport before the delivery
    /// confirmation comes back, for instance. There, the side effect can commit <i>before</i>
    /// cancellation is observed, so a cancelled attempt may already have gone through; retrying
    /// then risks delivering the same event twice. <c>SinkSharp.Sinks.Kafka.KafkaLogSink</c> is
    /// the motivating example — not a <c>cref</c> here, since <c>SinkSharp.Core</c> cannot
    /// reference a package that depends on it: a produce call already handed to
    /// <c>librdkafka</c> keeps sending to the broker even if the awaiting .NET code gives up on
    /// it.
    /// </para>
    /// <para>
    /// When <c>false</c>, a sink cancelled while genuinely in flight is not retried at all; it's
    /// recorded as a sink failure
    /// (<see cref="SinkSharp.Core.Pipeline.LogPipeline.SinkFailureCount"/>, the stderr line) with
    /// an outcome of "unconfirmed" — not claimed as delivered, and not silently dropped either,
    /// since it may well have gone through.
    /// </para>
    /// </remarks>
    bool SupportsSafeShutdownRetry => true;
}

/// <summary>Adds or updates properties on a <see cref="LogEvent"/> during the enrich stage.</summary>
public interface IEnricher
{
    /// <summary>Enriches the log event with additional properties.</summary>
    /// <param name="logEvent">The event being enriched.</param>
    /// <param name="bag">Property bag for adding or updating values.</param>
    void Enrich(LogEvent logEvent, IPropertyBag bag);
}

/// <summary>Renders a <see cref="LogEvent"/>'s message template into a human-readable string.</summary>
public interface IFormatter
{
    /// <summary>Formats the event's message template, substituting property values for placeholders.</summary>
    /// <param name="logEvent">The event to format.</param>
    /// <returns>The rendered message string.</returns>
    string Format(LogEvent logEvent);
}

/// <summary>Provides typed access to a <see cref="LogEvent"/>'s property dictionary during enrichment.</summary>
public interface IPropertyBag
{
    /// <summary>Adds a new property or updates the value of an existing one.</summary>
    /// <param name="key">Property name.</param>
    /// <param name="value">Property value.</param>
    void AddOrUpdate(string key, object? value);

    /// <summary>Attempts to retrieve a property value by key.</summary>
    /// <param name="key">Property name.</param>
    /// <param name="value">The value if found; otherwise <c>null</c>.</param>
    /// <returns><c>true</c> if the property exists; otherwise <c>false</c>.</returns>
    bool TryGet(string key, out object? value);

    /// <summary>All current properties as key-value pairs.</summary>
    IEnumerable<KeyValuePair<string, object?>> All { get; }
}
