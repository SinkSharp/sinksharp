using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pipeline;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core.Hosting;

/// <summary>
/// Startup service that wires HTTP context enrichers as caller-thread captures
/// after the DI container is fully built — before any requests are served.
///
/// HTTP context enrichers must capture values on the caller (HTTP request) thread
/// because <see cref="IHttpContextAccessor"/> uses AsyncLocal which is null on the
/// background drainer thread. <see cref="LogPipeline.RegisterHttpContextEnricher"/>
/// registers a plain <see cref="Action{LogEvent}"/> that closes over the accessor —
/// Core has no HTTP dependency.
/// </summary>
internal sealed class SinkSharpEnricherStartupService : IHostedService
{
    private readonly IServiceProvider _sp;

    public SinkSharpEnricherStartupService(IServiceProvider sp)
        => _sp = sp;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var accessor = _sp.GetService<IHttpContextAccessor>();
        if (accessor is null) return Task.CompletedTask;

        if (_sp.GetService<RequestIdEnricher>() is not null)
            LogPipeline.RegisterHttpContextEnricher(e =>
            {
                var id = accessor.HttpContext?.TraceIdentifier;
                if (id is not null) e.Properties.TryAdd("RequestId", id);
            });

        if (_sp.GetService<RequestPathEnricher>() is not null)
            LogPipeline.RegisterHttpContextEnricher(e =>
            {
                var ctx = accessor.HttpContext;
                if (ctx is null) return;
                if (ctx.Request.Method     is { } m) e.Properties.TryAdd("HttpMethod",  m);
                if (ctx.Request.Path.Value is { } p) e.Properties.TryAdd("RequestPath", p);
            });

        if (_sp.GetService<ElapsedTimeEnricher>() is not null)
            LogPipeline.RegisterHttpContextEnricher(e =>
            {
                var ctx = accessor.HttpContext;
                if (ctx is null) return;
                if (ctx.Items.TryGetValue(ElapsedTimeEnricher.StopwatchKey, out var obj)
                    && obj is System.Diagnostics.Stopwatch sw)
                    e.Properties.TryAdd("ElapsedMs", sw.ElapsedMilliseconds);
            });

        // UserContextEnricher: delegate to the registered singleton so that custom
        // claim types configured via AddSinkSharpUserContext(claims: [...]) are
        // honoured. The old code hardcoded "sub"/"name"/"role" and ignored the
        // caller's configuration entirely.
        // DirectBag is created fresh per invocation — thread-safe, no shared state.
        if (_sp.GetService<UserContextEnricher>() is { } userEnricher)
            LogPipeline.RegisterHttpContextEnricher(e =>
                userEnricher.Enrich(e, new DirectBag(e)));

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Per-invocation <see cref="IPropertyBag"/> that writes directly into a
/// <see cref="LogEvent"/>'s property dictionary.
/// Created fresh on each caller-thread capture invocation — no shared state,
/// thread-safe under concurrent HTTP requests.
/// Allows <see cref="UserContextEnricher.Enrich"/> to be reused from the
/// HTTP-thread capture lambda without duplicating claim-extraction logic.
/// </summary>
internal sealed class DirectBag(LogEvent e) : IPropertyBag
{
    /// <inheritdoc/>
    public void AddOrUpdate(string key, object? value)
        => e.Properties.TryAdd(key, value);

    /// <inheritdoc/>
    public bool TryGet(string key, out object? value)
        => e.Properties.TryGetValue(key, out value!);

    /// <inheritdoc/>
    public IEnumerable<KeyValuePair<string, object?>> All => e.Properties;
}
