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
