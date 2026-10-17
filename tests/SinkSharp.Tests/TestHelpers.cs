using SinkSharp.Core.Queue;
using SinkSharp.Core.Pipeline;
using SinkSharp.Core;

namespace SinkSharp.Tests;

/// <summary>
/// Thin wrapper that constructs an AsyncLogQueue from a pipeline.
/// AsyncLogQueue implements IAsyncDisposable — this wrapper bridges to IDisposable
/// for synchronous test teardown.
/// </summary>
internal sealed class AsyncLogQueueWrapper : IDisposable
{
    public AsyncLogQueue Queue { get; }

    public AsyncLogQueueWrapper(LogPipeline pipeline, int capacity = 1000)
    {
        Queue = new AsyncLogQueue(pipeline, capacity);
    }

    public void Dispose() => Queue.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

/// <summary>
/// Test-only IPropertyBag implementation.
/// SinkSharp.Core.Pipeline.PropertyBag is internal — this wraps
/// LogEvent.Properties directly for use in enricher unit tests.
/// </summary>
internal sealed class TestPropertyBag : SinkSharp.Core.Abstractions.IPropertyBag
{
    private readonly LogEvent _logEvent;
    public TestPropertyBag(LogEvent logEvent) => _logEvent = logEvent;

    public void AddOrUpdate(string key, object? value)
        => _logEvent.Properties[key] = value;

    public bool TryGet(string key, out object? value)
        => _logEvent.Properties.TryGetValue(key, out value);

    public IEnumerable<KeyValuePair<string, object?>> All => _logEvent.Properties;
}
