using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
