using Microsoft.Extensions.Logging;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core;

/// <summary>MEL <see cref="ILoggerFactory"/> implementation that creates per-category <see cref="SinkSharpLogger"/> instances.</summary>
public sealed class SinkSharpLoggerFactory : ILoggerFactory
{
    private readonly AsyncLogQueue              _queue;
    private readonly LogLevel                  _defaultLevel;
    private readonly Dictionary<string, LogLevel> _categoryLevels;

    /// <summary>Creates a factory. Use <see cref="SinkSharpBuilder.BuildLoggerFactory"/> instead.</summary>
    public SinkSharpLoggerFactory(
        AsyncLogQueue queue,
        LogLevel defaultLevel,
        Dictionary<string, LogLevel>? categoryLevels = null)
    {
        _queue          = queue;
        _defaultLevel   = defaultLevel;
        _categoryLevels = categoryLevels ?? [];
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName)
    {
        var level = ResolveLevelForCategory(categoryName);
        return new SinkSharpLogger(categoryName, _queue, level);
    }

    /// <inheritdoc/>
    public void AddProvider(ILoggerProvider provider) { }

    /// <inheritdoc/>
    public void Dispose() => _queue.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));

    private LogLevel ResolveLevelForCategory(string category)
    {
        if (_categoryLevels.Count == 0) return _defaultLevel;

        string? bestMatch = null;
        foreach (var prefix in _categoryLevels.Keys)
        {
            if (category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (bestMatch is null || prefix.Length > bestMatch.Length)
                    bestMatch = prefix;
            }
        }
        return bestMatch is not null ? _categoryLevels[bestMatch] : _defaultLevel;
    }
}
