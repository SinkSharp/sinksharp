using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
                if (ctx.Request.Method    is { } m) e.Properties.TryAdd("HttpMethod",  m);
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

        if (_sp.GetService<UserContextEnricher>() is not null)
            LogPipeline.RegisterHttpContextEnricher(e =>
            {
                var ctx = accessor.HttpContext;
                if (ctx is null) return;
                var user = ctx.User;
                if (user.Identity?.IsAuthenticated != true) return;
                if (user.FindFirst("sub")?.Value  is { } id)   e.Properties.TryAdd("UserId",   id);
                if (user.FindFirst("name")?.Value is { } name) e.Properties.TryAdd("UserName", name);
                if (user.FindFirst("role")?.Value is { } role) e.Properties.TryAdd("UserRole", role);
            });

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
