using Microsoft.Extensions.Logging;
using SinkSharp.Core.Queue;
using SinkSharp.Core.Sampling;

namespace SinkSharp.Core;

/// <summary>MEL <see cref="ILoggerFactory"/> implementation that creates per-category <see cref="SinkSharpLogger"/> instances.</summary>
public sealed class SinkSharpLoggerFactory : ILoggerFactory
{
    private readonly AsyncLogQueue                  _queue;
    private readonly LogLevel                      _defaultLevel;
    private readonly Dictionary<string, LogLevel>   _categoryLevels;
    private readonly List<Func<LogEvent, bool>>?    _filters;
    private readonly ISampler?                         _sampler;

    // #11 — Dynamic minimum level at runtime.
    // volatile ensures reads on any thread see the latest write without a lock.
    // LogLevel.None (6) = no override — use per-category or default level.
    private static volatile LogLevel _runtimeLevel = LogLevel.None;

    /// <summary>
    /// Gets or sets the global minimum level at runtime — overrides the startup level
    /// and all category overrides while set. Set back to <see cref="LogLevel.None"/>
    /// to restore normal level resolution.
    ///
    /// <code>
    /// // Enable debug logs temporarily to diagnose a production issue:
    /// SinkSharpLogger.SetGlobalLevel(LogLevel.Debug);
    ///
    /// // Restore normal level:
    /// SinkSharpLogger.SetGlobalLevel(LogLevel.None);
    /// </code>
    ///
    /// Thread-safe — backed by a <c>volatile</c> field, no lock on the hot path.
    /// </summary>
    public static void SetGlobalLevel(LogLevel level) => _runtimeLevel = level;

    /// <summary>Returns the current runtime override, or <see cref="LogLevel.None"/> if not set.</summary>
    public static LogLevel GetGlobalLevel() => _runtimeLevel;

    /// <summary>Creates a factory. Use <see cref="SinkSharpBuilder.BuildLoggerFactory"/> instead.</summary>
    public SinkSharpLoggerFactory(
        AsyncLogQueue queue,
        LogLevel defaultLevel,
        Dictionary<string, LogLevel>? categoryLevels = null,
        List<Func<LogEvent, bool>>? filters = null,
        ISampler? sampler = null)
    {
        _queue          = queue;
        _defaultLevel   = defaultLevel;
        _categoryLevels = categoryLevels ?? [];
        _filters        = filters;
        _sampler        = sampler;
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName)
    {
        var level = ResolveLevelForCategory(categoryName);
        return new SinkSharpLogger(categoryName, _queue, level, this, _filters, _sampler);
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
            // Require a category boundary: exact match OR prefix followed by '.'.
            // Without the boundary, "Microsoft" would incorrectly match "MicrosoftExtra".
            if (category.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                (category.Length > prefix.Length &&
                 category[prefix.Length] == '.' &&
                 category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if (bestMatch is null || prefix.Length > bestMatch.Length)
                    bestMatch = prefix;
            }
        }
        return bestMatch is not null ? _categoryLevels[bestMatch] : _defaultLevel;
    }
}
