using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SinkSharp.Sinks.Dashboard.History;
using SinkSharp.Sinks.Dashboard.Redis;

// Same namespace as AddSinkSharpDashboard / AddSinkSharpDashboardRedis so no extra using is needed.
namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Registers Redis Streams as the dashboard history store.
/// </summary>
public static class DashboardRedisStreamsExtensions
{
    /// <summary>
    /// Keeps dashboard history in a Redis Stream: it survives restarts and is shared by
    /// every pod that uses the same <see cref="RedisStreamHistoryOptions.StreamKey"/>.
    /// Call it alongside <c>AddSinkSharpDashboard</c> or <c>AddSinkSharpDashboardRedis</c>
    /// (either order).
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddSinkSharpDashboard(dashSink);
    /// builder.Services.AddSinkSharpDashboardRedisStreams(o =>
    /// {
    ///     o.ConnectionString = builder.Configuration["Redis:ConnectionString"];
    ///     o.RetentionDays    = 7;
    /// });
    /// </code>
    /// </example>
    public static IServiceCollection AddSinkSharpDashboardRedisStreams(
        this IServiceCollection services, Action<RedisStreamHistoryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var options = new RedisStreamHistoryOptions();
        configure(options);
        options.Validate();

        // Replace the default in-memory store. Registered through a factory so the
        // container owns the instance and disposes (flushes) it on shutdown.
        services.RemoveAll<IDashboardHistoryStore>();
        services.AddSingleton<IDashboardHistoryStore>(_ => new RedisStreamHistoryStore(options));
        return services;
    }

    /// <summary>
    /// Multi-pod setup in one call: the Redis SignalR backplane for the live stream
    /// (Pub/Sub) plus Redis Streams for shared, persistent history.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddSinkSharpDashboardRedis(dashSink,
    ///     signalR => signalR.AddStackExchangeRedis(redis),
    ///     streams => { streams.ConnectionString = redis; streams.RetentionDays = 7; });
    /// </code>
    /// </example>
    public static IServiceCollection AddSinkSharpDashboardRedis(
        this IServiceCollection services, DashboardSink sink,
        Action<ISignalRServerBuilder> configureSignalR,
        Action<RedisStreamHistoryOptions> configureStreams)
    {
        services.AddSinkSharpDashboardRedis(sink, configureSignalR);
        return services.AddSinkSharpDashboardRedisStreams(configureStreams);
    }
}
