using Microsoft.Extensions.Logging;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Sampling;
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
    private LogLevel _minimumLevel = LogLevel.Information;
    private int _queueCapacity = 50_000;

    private readonly List<IEnricher> _enrichers = [];
    private readonly List<Func<LogEvent, bool>?> _enricherGuards = [];  // parallel; null = always run (#8)
    private readonly List<ISink> _sinks = [];
    private readonly List<LogLevel> _sinkLevels = [];  // parallel to _sinks
    private readonly Dictionary<string, LogLevel> _categoryLevels = [];
    private readonly List<Func<LogEvent, bool>> _filters = [];  // #12
    private IFormatter _formatter = new DefaultFormatter();
    private ISampler? _sampler;
    // v1.1: deferred user context — registered as caller-thread capture by SinkSharpEnricherStartupService
    internal bool      HasDeferredUserContext;
    internal string[]? DeferredUserContextClaims;
    private AsyncLogQueue? _sharedQueue;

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

    /// <summary>
    /// Sets the bounded channel capacity for Info/Debug/Warn events. Default: 50,000.
    /// Error/Critical events bypass this entirely — they use a separate unbounded
    /// channel and are never dropped, regardless of this setting.
    ///
    /// The queue is striped across CPU cores (one per core, up to 16) for parallel
    /// draining, but as of 1.0.11 this capacity itself is a single shared budget
    /// gated by one global occupancy counter — it is NOT divided per stripe, so
    /// whichever stripe(s) actually receive traffic under a burst can use the
    /// whole budget rather than being capped by an even per-stripe slice. Monitor
    /// <see cref="AsyncLogQueue.TotalDropped"/> in production so a capacity that's
    /// too tight for your actual peak shows up as a metric, not a surprise.
    /// </summary>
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
    /// Registers user context enrichment (UserId, UserName, UserRole from default JWT claims:
    /// sub, name, role) as a caller-thread capture — reads from HttpContext on the request
    /// thread where IHttpContextAccessor works. Safe for anonymous requests (skips silently).
    /// Call builder.Services.AddHttpContextAccessor() before this.
    /// </summary>
    public SinkSharpBuilder WithUserContext()
    { HasDeferredUserContext = true; DeferredUserContextClaims = null; return this; }

    /// <summary>
    /// Registers user context enrichment with custom claim types as a caller-thread capture.
    /// Each claim type is stamped as a property; unknown types use the claim type as the property name.
    /// Example: .WithUserContext(claims: ["userId", "personaId", "solutionName"])
    /// </summary>
    public SinkSharpBuilder WithUserContext(string[] claims)
    { HasDeferredUserContext = true; DeferredUserContextClaims = claims; return this; }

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

    /// <summary>
    /// Adds the <see cref="Enrichers.MachineNameEnricher"/> to stamp <c>MachineName</c>
    /// on every log event. Use this when you want just the machine name without the
    /// full <see cref="WithEnvironment"/> block. Works in all project types.
    /// </summary>
    public SinkSharpBuilder WithMachineName()
        => AddEnricher(new MachineNameEnricher());

    /// <summary>
    /// Adds the <see cref="Enrichers.RequestPathEnricher"/> to stamp <c>HttpMethod</c>
    /// and <c>RequestPath</c> on every log event.
    /// Web API / Minimal API only — silently skips outside HTTP requests.
    /// Requires <c>IHttpContextAccessor</c> from DI.
    /// </summary>
    public SinkSharpBuilder WithRequestPath(Microsoft.AspNetCore.Http.IHttpContextAccessor accessor)
        => AddEnricher(new RequestPathEnricher(accessor));

    /// <summary>
    /// Adds the <see cref="Enrichers.ElapsedTimeEnricher"/> to stamp <c>ElapsedMs</c>
    /// (milliseconds since request start) on every log event.
    /// Requires <c>app.UseSinkSharp()</c> in the middleware pipeline to start the stopwatch.
    /// Web API / Minimal API only — silently skips outside HTTP requests.
    /// Requires <c>IHttpContextAccessor</c> from DI.
    /// </summary>
    public SinkSharpBuilder WithElapsedTime(Microsoft.AspNetCore.Http.IHttpContextAccessor accessor)
        => AddEnricher(new ElapsedTimeEnricher(accessor));

    /// <summary>
    /// Adds the <see cref="Enrichers.StaticPropertyEnricher"/> to stamp a fixed key/value pair
    /// on every log event. The value is captured once, at registration time — use this to tag
    /// every log line from an app or component with a constant identifier.
    ///
    /// <code>
    /// .WithProperty("Application", "Campaign.Api")
    /// .WithProperty("Region", "APAC")
    /// </code>
    /// </summary>
    public SinkSharpBuilder WithProperty(string key, object? value)
        => AddEnricher(new StaticPropertyEnricher(key, value));

    /// <summary>Adds a custom enricher to the pipeline.</summary>
    public SinkSharpBuilder WithEnricher(IEnricher enricher)
        => AddEnricher(enricher);

    /// <summary>
    /// Adds a custom enricher that only runs when <paramref name="when"/> returns true.
    /// The predicate is evaluated on the drainer thread — useful for skipping expensive
    /// enrichers for low-level events.
    ///
    /// <code>
    /// .WithEnricher(new TimestampEnricher(), when: e => e.Level >= LogLevel.Warning)
    /// .WithEnricher(new AzureEnricher(),     when: e => e.Category.StartsWith("MyApp"))
    /// // TimestampEnricher: bag.AddOrUpdate("UtcTimestamp", DateTime.UtcNow.ToString("O"))
    /// </code>
    /// </summary>
    public SinkSharpBuilder WithEnricher(IEnricher enricher, Func<LogEvent, bool> when)
    {
        _enrichers.Add(enricher);
        _enricherGuards.Add(when);
        return this;
    }

    /// <summary>
    /// Adds a structured event filter. Events for which <paramref name="predicate"/> returns
    /// <c>false</c> are dropped before enqueue — zero allocation for dropped events.
    /// Multiple filters are AND-ed: an event must pass all filters to be enqueued.
    ///
    /// <code>
    /// .Filter(e => !e.MessageTemplate.Contains("health"))   // drop health check noise
    /// .Filter(e => e.Level >= LogLevel.Warning ||
    ///              e.Category.StartsWith("MyApp"))           // composite condition
    /// </code>
    /// </summary>
    public SinkSharpBuilder Filter(Func<LogEvent, bool> predicate)
    {
        _filters.Add(predicate);
        return this;
    }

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
        var queue = GetOrCreateQueue();
        var level = ResolveLevelForCategory(category);
        var filters = _filters.Count > 0
            ? new List<Func<LogEvent, bool>>([.. _filters])
            : (List<Func<LogEvent, bool>>?)null;
        return new SinkSharpLogger(category, queue, level, filters: filters, sampler: _sampler);
    }

    /// <summary>
    /// Builds a <see cref="SinkSharpLoggerFactory"/> for use with ASP.NET Core DI
    /// (<c>builder.Services.AddSinkSharp()</c>).
    /// </summary>
    public SinkSharpLoggerFactory BuildLoggerFactory()
    {
        var queue = GetOrCreateQueue();
        var filters = _filters.Count > 0
            ? new List<Func<LogEvent, bool>>([.. _filters])
            : (List<Func<LogEvent, bool>>?)null;
        return new SinkSharpLoggerFactory(queue, _minimumLevel, _categoryLevels, filters, _sampler);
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

        // Find the longest matching prefix.
        // Require a category boundary: exact match OR prefix followed by '.'.
        // Without the boundary, "Microsoft" would incorrectly match "MicrosoftExtra".
        string? bestMatch = null;
        foreach (var prefix in _categoryLevels.Keys)
        {
            if (category.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                (category.Length > prefix.Length &&
                 category[prefix.Length] == '.' &&
                 category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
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
        var guards = _enricherGuards.Any(g => g is not null)
            ? new List<Func<LogEvent, bool>?>([.. _enricherGuards])
            : (List<Func<LogEvent, bool>?>?)null;
        var pipeline = new LogPipeline(
            _minimumLevel, _enrichers, _sinks,
            [.. _sinkLevels], _formatter, guards);
        _sharedQueue = new AsyncLogQueue(pipeline, _queueCapacity);
        return _sharedQueue;
    }

    private SinkSharpBuilder AddEnricher(IEnricher e)
    {
        _enrichers.Add(e);
        _enricherGuards.Add(null); // null = no guard — always run
        return this;
    }
    // ── Sampling ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Adds a sampler that probabilistically drops events before enqueue.
    /// Warning, Error, and Critical are always kept regardless of sample rate.
    /// Only Debug, Trace, and Information are subject to sampling.
    /// <code>
    /// .WithSampling(new SamplingOptions { [LogLevel.Debug] = 0.10 }) // keep 10% of Debug
    /// .WithSampling(rate: 0.10, maxLevel: LogLevel.Debug)            // simple overload
    /// </code>
    /// </summary>
    public SinkSharpBuilder WithSampling(SamplingOptions options)
    { _sampler = new PercentageSampler(options); return this; }

    /// <summary>Keeps <paramref name="rate"/> fraction of events at or below <paramref name="maxLevel"/>.</summary>
    public SinkSharpBuilder WithSampling(double rate, LogLevel maxLevel = LogLevel.Debug)
    { _sampler = new PercentageSampler(rate, maxLevel); return this; }

    /// <summary>Adds a custom <see cref="ISampler"/> implementation.</summary>
    public SinkSharpBuilder WithSampling(ISampler sampler)
    { _sampler = sampler; return this; }
}


