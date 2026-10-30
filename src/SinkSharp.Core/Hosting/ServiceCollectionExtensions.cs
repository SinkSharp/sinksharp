using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Health;
using SinkSharp.Core.Hosting;
using SinkSharp.Core.Queue;

namespace SinkSharp.Core;

/// <summary>
/// DI registration extensions for ASP.NET Core / Generic Host.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers SinkSharp as the ILoggerFactory.
    /// Queue drains automatically on app shutdown via IHostedService.
    ///
    ///   builder.Services.AddSinkSharp(options => options
    ///       .MinimumLevel(LogLevel.Information)
    ///       .WithCorrelationId()
    ///       .WithEnvironment(appName, env)
    ///       .WithPiiMasking()
    ///       .WriteTo(new ColoredConsoleSink())
    ///       .WriteTo(new RollingFileSink("logs", appName)));
    ///
    /// Add app.UseSinkSharp() in the app pipeline to handle X-Correlation-Id automatically.
    /// Add builder.Services.AddHttpContextAccessor() before WithRequestId() or WithUserContext().
    /// </summary>
    public static IServiceCollection AddSinkSharp(
        this IServiceCollection services,
        Action<SinkSharpBuilder> configure)
    {
        var builder = SinkSharpBuilder.Create();
        configure(builder);

        var factory = builder.BuildLoggerFactory();
        var queue   = builder.GetQueue();

        services.AddSingleton<ILoggerFactory>(factory);
        services.AddSingleton<AsyncLogQueue>(queue);
        services.AddHostedService<SinkSharpHostedService>();

        // If WithUserContext() was called on the builder without an accessor argument,
        // register the UserContextEnricher singleton here so SinkSharpEnricherStartupService
        // can resolve it via GetService<UserContextEnricher>().
        if (builder.HasDeferredUserContext)
        {
            services.AddSingleton<UserContextEnricher>(sp =>
            {
                var accessor = sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
                return builder.DeferredUserContextClaims is { } claims
                    ? new UserContextEnricher(accessor, claims)
                    : new UserContextEnricher(accessor);
            });
        }

        // Wires HTTP context enrichers as caller-thread captures after the container is built.
        services.AddHostedService<SinkSharpEnricherStartupService>();

        return services;
    }

    /// <summary>
    /// Registers the <see cref="Enrichers.RequestIdEnricher"/> into the DI container.
    /// Requires <c>IHttpContextAccessor</c> — call <c>builder.Services.AddHttpContextAccessor()</c> first.
    ///
    /// <code>
    /// builder.Services.AddHttpContextAccessor();
    /// builder.Services.AddSinkSharp(options => options ...);
    /// builder.Services.AddSinkSharpRequestId();
    /// </code>
    /// </summary>
    public static IServiceCollection AddSinkSharpRequestId(this IServiceCollection services)
    {
        // Callers must register AddHttpContextAccessor() themselves — it lives in
        // Microsoft.AspNetCore.Http which requires the Web SDK, not available here in Core.
        services.AddSingleton<RequestIdEnricher>(sp =>
            new RequestIdEnricher(sp.GetRequiredService<IHttpContextAccessor>()));
        return services;
    }

    /// <summary>
    /// Registers the <see cref="Enrichers.UserContextEnricher"/> into the DI container.
    /// Safe for anonymous endpoints — silently skips unauthenticated requests.
    /// Requires <c>IHttpContextAccessor</c> — call <c>builder.Services.AddHttpContextAccessor()</c> first.
    ///
    /// <code>
    /// builder.Services.AddHttpContextAccessor();
    /// builder.Services.AddSinkSharp(options => options ...);
    /// builder.Services.AddSinkSharpUserContext();
    /// // optionally with custom claims:
    /// builder.Services.AddSinkSharpUserContext(claims: new[] { "sub", "email", "role" });
    /// </code>
    /// </summary>
    public static IServiceCollection AddSinkSharpUserContext(
        this IServiceCollection services,
        string[]? claims = null)
    {
        // Callers must register AddHttpContextAccessor() themselves.
        services.AddSingleton<UserContextEnricher>(sp =>
        {
            var accessor = sp.GetRequiredService<IHttpContextAccessor>();
            return claims is null
                ? new UserContextEnricher(accessor)
                : new UserContextEnricher(accessor, claims);
        });
        return services;
    }

    /// <summary>
    /// Registers the <see cref="Enrichers.RequestPathEnricher"/> into the DI container.
    /// Stamps <c>HttpMethod</c> and <c>RequestPath</c> on every log event.
    /// Requires <c>IHttpContextAccessor</c> — call <c>builder.Services.AddHttpContextAccessor()</c> first.
    /// Web API / Minimal API only — silently skips outside HTTP requests.
    /// </summary>
    public static IServiceCollection AddSinkSharpRequestPath(this IServiceCollection services)
    {
        services.AddSingleton<RequestPathEnricher>(sp =>
            new RequestPathEnricher(sp.GetRequiredService<IHttpContextAccessor>()));
        return services;
    }

    /// <summary>
    /// Registers the <see cref="Enrichers.ElapsedTimeEnricher"/> into the DI container.
    /// Stamps <c>ElapsedMs</c> (milliseconds since request start) on every log event.
    /// Requires <c>app.UseSinkSharp()</c> in the middleware pipeline to start the stopwatch.
    /// Requires <c>IHttpContextAccessor</c> — call <c>builder.Services.AddHttpContextAccessor()</c> first.
    /// Web API / Minimal API only — silently skips outside HTTP requests.
    /// </summary>
    public static IServiceCollection AddSinkSharpElapsedTime(this IServiceCollection services)
    {
        services.AddSingleton<ElapsedTimeEnricher>(sp =>
            new ElapsedTimeEnricher(sp.GetRequiredService<IHttpContextAccessor>()));
        return services;
    }

    /// <summary>
    /// Registers SinkSharp AND its IHealthCheck in one call.
    ///
    ///   builder.Services.AddSinkSharpWithHealth(options => options
    ///       .MinimumLevel(LogLevel.Information)
    ///       .WithCorrelationId()
    ///       .WithPiiMasking()
    ///       .WriteTo(new ColoredConsoleSink())
    ///       .WriteTo(new RollingFileSink("logs", appName)));
    ///
    ///   app.MapHealthChecks("/health");
    ///   // GET /health → 200 Healthy / 200 Degraded / 503 Unhealthy
    /// </summary>
    public static IServiceCollection AddSinkSharpWithHealth(
        this IServiceCollection services,
        Action<SinkSharpBuilder> configure,
        string healthCheckName = "sinksharp",
        int    warnAt          = 10_000,
        long   unhealthyAt     = 1)
    {
        services.AddSinkSharp(configure);
        services.AddHealthChecks()
                .AddSinkSharp(healthCheckName, warnAt, unhealthyAt);
        return services;
    }
}
