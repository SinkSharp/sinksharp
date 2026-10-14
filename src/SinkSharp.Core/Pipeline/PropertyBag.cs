using System.Runtime.CompilerServices;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Pipeline;

/// <summary>
/// Wraps LogEvent.Properties as IPropertyBag for enrichers.
/// Writes go directly to the Dictionary — standard Dictionary performance.
/// </summary>
internal sealed class PropertyBag : IPropertyBag
{
    private readonly LogEvent _event;

    public PropertyBag(LogEvent logEvent) => _event = logEvent;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddOrUpdate(string key, object? value)
        => _event.Properties[key] = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(string key, out object? value)
        => _event.Properties.TryGetValue(key, out value);

    public IEnumerable<KeyValuePair<string, object?>> All => _event.Properties;
}
