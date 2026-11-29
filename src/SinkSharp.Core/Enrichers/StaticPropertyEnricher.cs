using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Stamps a single fixed key/value pair on every log event. The value is captured once,
/// at registration time, and never re-evaluated per event — zero runtime cost beyond the
/// one dictionary write every enricher already performs.
///
/// Use this to tag every log line from an app or component with a constant identifier
/// (an app name, a deployment slot, a region) without writing a custom <see cref="IEnricher"/>.
///
/// <code>
/// .WithProperty("Application", "Campaign.Api")
/// .WithProperty("Region", "APAC")
/// </code>
/// </summary>
public sealed class StaticPropertyEnricher : IEnricher
{
    private readonly string _key;
    private readonly object? _value;

    /// <summary>Creates an enricher that stamps <paramref name="key"/> with <paramref name="value"/> on every event.</summary>
    public StaticPropertyEnricher(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _key = key;
        _value = value;
    }

    /// <inheritdoc/>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
        => bag.AddOrUpdate(_key, _value);
}
