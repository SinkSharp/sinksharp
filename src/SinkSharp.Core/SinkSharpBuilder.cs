using Microsoft.Extensions.Logging;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pipeline;
using SinkSharp.Core.Pool;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core;

/// <summary>
/// Fluent builder — creates the shared AsyncLogQueue and wires everything up.
///
///   var logger = SinkSharpBuilder
///       .Create()
///       .MinimumLevel(LogLevel.Information)
///       .MinimumLevelFor("Microsoft", LogLevel.Warning)   // NEW v0.2
///       .MinimumLevelFor("System",    LogLevel.Error)     // NEW v0.2
///       .WithCorrelationId()
///       .WithEnvironment("MyApp", "Production")
///       .WithPiiMasking()
///       .QueueCapacity(100_000)
///       .WriteTo(new ColoredConsoleSink())
///       .WriteTo(new RollingFileSink("logs", "MyApp"))
///       .BuildLogger("MyApp.OrderService");
/// </summary>
public sealed class SinkSharpBuilder
{
    private LogLevel _minimumLevel   = LogLevel.Information;
    private int      _queueCapacity  = 50_000;

    private readonly List<IEnricher>                    _enrichers      = [];
    private readonly List<ISink>                        _sinks          = [];
    private readonly List<LogLevel>                     _sinkLevels     = [];  // parallel to _sinks
    private readonly Dictionary<string, LogLevel>       _categoryLevels = [];
    private IFormatter                                  _formatter      = new DefaultFormatter();
    private AsyncLogQueue?                              _sharedQueue;

    private SinkSharpBuilder() { }
    /// <summary>Creates a new <see cref="SinkSharpBuilder"/> with default settings.</summary>
    public static SinkSharpBuilder Create() => new();

    // ── Level ──────────────────────────────────────────────────────────────

    /// <summary>Sets the global minimum log level. Events below this are discarded before enqueue.</summary>
    public SinkSharpBuilder MinimumLevel(LogLevel level)
    { _minimumLevel = level; return this; }

    /// <summary>
    /// Override minimum level for a specific category prefix.
    /// e.g. .MinimumLevelFor("Microsoft", LogLevel.Warning)
    ///       suppresses Microsoft.* Info noise in ASP.NET apps.
    /// </summary>
    public SinkSharpBuilder MinimumLevelFor(string categoryPrefix, LogLevel level)
    { _categoryLevels[categoryPrefix] = level; return this; }

    // ── Queue ──────────────────────────────────────────────────────────────

    /// <summary>Sets the bounded channel capacity for Info/Debug/Warn events. Default: 50,000.</summary>
    public SinkSharpBuilder QueueCapacity(int capacity)
    { _queueCapacity = capacity; return this; }

    // ── Enrichers ──────────────────────────────────────────────────────────

    /// <summary>Adds the <see cref="Enrichers.CorrelationIdEnricher"/> to propagate ambient correlation IDs.</summary>
    public SinkSharpBuilder WithCorrelationId()
        => AddEnricher(new CorrelationIdEnricher());

    /// <summary>Adds the <see cref="Enrichers.EnvironmentEnricher"/> to stamp AppName, Environment, and MachineName.</summary>
    public SinkSharpBuilder WithEnvironment(string appName, string environment)
        => AddEnricher(new EnvironmentEnricher(appName, environment));

    /// <summary>Adds the <see cref="Enrichers.PiiMaskingEnricher"/> to redact emails, card numbers, SSNs, and phones.</summary>
    public SinkSharpBuilder WithPiiMasking()
        => AddEnricher(new PiiMaskingEnricher());

    /// <summary>
    /// Adds the <see cref="Enrichers.RequestIdEnricher"/> to stamp <c>RequestId</c>
    /// from <see cref="Microsoft.AspNetCore.Http.HttpContext.TraceIdentifier"/> on every event.
    /// Requires <c>IHttpContextAccessor</c> from DI —
    /// call <c>builder.Services.AddHttpContextAccessor()</c> first.
    /// </summary>
    public SinkSharpBuilder WithRequestId(Microsoft.AspNetCore.Http.IHttpContextAccessor accessor)
        => AddEnricher(new RequestIdEnricher(accessor));

    /// <summary>
    /// Adds the <see cref="Enrichers.UserContextEnricher"/> to stamp authenticated user identity
    /// (<c>UserId</c>, <c>UserName</c>, <c>UserRole</c>) on every event.
    /// Safe for anonymous endpoints — silently skips unauthenticated requests.
    /// Requires <c>IHttpContextAccessor</c> from DI —
    /// call <c>builder.Services.AddHttpContextAccessor()</c> first.
    /// </summary>
    public SinkSharpBuilder WithUserContext(Microsoft.AspNetCore.Http.IHttpContextAccessor accessor)
        => AddEnricher(new UserContextEnricher(accessor));

    /// <summary>
    /// Adds the <see cref="Enrichers.UserContextEnricher"/> with custom claim types.
    /// Each claim type is stamped as a property; unknown types use the claim type as the property name.
    /// Safe for anonymous endpoints — silently skips unauthenticated requests.
    /// </summary>
    public SinkSharpBuilder WithUserContext(
        Microsoft.AspNetCore.Http.IHttpContextAccessor accessor,
        string[] claims)
        => AddEnricher(new UserContextEnricher(accessor, claims));

    /// <summary>Adds a custom enricher to the pipeline.</summary>
    public SinkSharpBuilder WithEnricher(IEnricher enricher)
        => AddEnricher(enricher);

    // ── Sinks ──────────────────────────────────────────────────────────────

    /// <summary>Adds a sink to receive processed log events.</summary>
    public SinkSharpBuilder WriteTo(ISink sink)
    {
        _sinks.Add(sink);
        _sinkLevels.Add(LogLevel.None); // LogLevel.None = no per-sink guard
        return this;
    }

    /// <summary>
    /// Adds a sink with its own minimum log level, independent of the global minimum.
    /// Events below <paramref name="minLevel"/> are silently skipped for this sink only.
    /// <example>
    /// <code>
    /// .WriteTo(new ColoredConsoleSink(), minLevel: LogLevel.Debug)
    /// .WriteTo(new RollingFileSink("logs", "MyApp"), minLevel: LogLevel.Warning)
    /// .WithDashboard(out dashSink, minLevel: LogLevel.Information)
    /// </code>
    /// </example>
    /// </summary>
    public SinkSharpBuilder WriteTo(ISink sink, LogLevel minLevel)
    {
        _sinks.Add(sink);
        _sinkLevels.Add(minLevel);
        return this;
    }

    // ── Formatter ─────────────────────────────────────────────────────────

    /// <summary>Replaces the default message template formatter.</summary>
    public SinkSharpBuilder UseFormatter(IFormatter formatter)
    { _formatter = formatter; return this; }

    // ── Build ──────────────────────────────────────────────────────────────
    /// <summary>
    /// 
    /// </summary>
    /// <param name="category"></param>
    /// <returns></returns>
    public SinkSharpLogger BuildLogger(string category = "Application")
    {
        var queue   = GetOrCreateQueue();
        var level   = ResolveLevelForCategory(category);
        return new SinkSharpLogger(category, queue, level);
    }
    /// <summary>
    /// 
    /// </summary>
    /// <returns></returns>
    public SinkSharpLoggerFactory BuildLoggerFactory()
    {
        var queue = GetOrCreateQueue();
        return new SinkSharpLoggerFactory(queue, _minimumLevel, _categoryLevels);
    }

    /// <summary>Returns the shared queue, building it if not yet created.</summary>
    public AsyncLogQueue GetQueue() => GetOrCreateQueue();

    /// <summary>
    /// Resolves the effective log level for a category,
    /// applying the most-specific prefix override if any.
    /// </summary>
    public LogLevel ResolveLevelForCategory(string category)
    {
        if (_categoryLevels.Count == 0) return _minimumLevel;

        // Find the longest matching prefix
        string? bestMatch = null;
        foreach (var prefix in _categoryLevels.Keys)
        {
            if (category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (bestMatch is null || prefix.Length > bestMatch.Length)
                    bestMatch = prefix;
            }
        }
        return bestMatch is not null ? _categoryLevels[bestMatch] : _minimumLevel;
    }

    private AsyncLogQueue GetOrCreateQueue()
    {
        if (_sharedQueue is not null) return _sharedQueue;
        var pipeline = new LogPipeline(_minimumLevel, _enrichers, _sinks, [.. _sinkLevels], _formatter);
        _sharedQueue = new AsyncLogQueue(pipeline, _queueCapacity);
        return _sharedQueue;
    }

    private SinkSharpBuilder AddEnricher(IEnricher e)
    { _enrichers.Add(e); return this; }
}
