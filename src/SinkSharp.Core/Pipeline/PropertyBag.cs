using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Pipeline;

internal sealed class PropertyBag : IPropertyBag
{
    private readonly Dictionary<string, object?> _store;

    /// <summary>Creates a property bag wrapping the event's property dictionary.</summary>
    public PropertyBag(Dictionary<string, object?> store) => _store = store;

    /// <inheritdoc/>
    public void AddOrUpdate(string key, object? value) => _store[key] = value;

    /// <inheritdoc/>
    public bool TryGet(string key, out object? value) => _store.TryGetValue(key, out value);

    /// <inheritdoc/>
    public IEnumerable<KeyValuePair<string, object?>> All => _store;
}
