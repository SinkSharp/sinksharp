using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.Dashboard.Server;

namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Extension methods for adding the SinkSharp dashboard sink to a
/// <see cref="SinkSharpBuilder"/> pipeline.
/// </summary>
public static class DashboardExtensions
{
    /// <summary>
    /// Adds the dashboard sink to the pipeline.
    /// Returns the <see cref="DashboardSink"/> so you can mount it
    /// using whichever approach fits your app type:
    ///
    /// <para><b>Web API / Minimal API (recommended):</b>
    /// Mount on the existing host — same port, no extra server.</para>
    /// <code>
    /// // builder setup
    /// builder.Services.AddSinkSharp(o => o
    ///     .WithDashboard(out var dashSink)
    ///     .WriteTo(new ColoredConsoleSink()));
    /// builder.Services.AddSinkSharpDashboard(dashSink);
    ///
    /// // app setup
    /// app.UseSinkSharpDashboard("/sinksharp/dashboard");
    /// // → https://localhost:5001/sinksharp/dashboard
    /// </code>
    ///
    /// <para><b>Worker Service / Console App:</b>
    /// Spin up a standalone server on its own port.</para>
    /// <code>
    /// var logger = SinkSharpBuilder.Create()
    ///     .WithDashboard(out var dashSink)
    ///     .WriteTo(new ColoredConsoleSink())
    ///     .BuildLogger("MyWorker");
    ///
    /// var server = new DashboardServer(dashSink, port: 5341);
    /// await server.StartAsync();
    /// // → http://localhost:5341
    /// </code>
    /// </summary>
    /// <param name="builder">The <see cref="SinkSharpBuilder"/> to configure.</param>
    /// <param name="sink">The created <see cref="DashboardSink"/> — pass to DI or <see cref="DashboardServer"/>.</param>
    /// <param name="bufferSize">Recent event buffer size for new connections. Default: 500.</param>
    public static SinkSharpBuilder WithDashboard(
        this SinkSharpBuilder builder,
        out DashboardSink sink,
        int bufferSize = 500)
    {
        var buffer = new LogBuffer(bufferSize);
        sink = new DashboardSink(buffer);
        return builder.WriteTo(sink);
    }

    /// <summary>
    /// Adds the dashboard sink with its own minimum log level.
    /// Events below <paramref name="minLevel"/> are not streamed to the dashboard,
    /// even if a different sink receives them.
    /// </summary>
    public static SinkSharpBuilder WithDashboard(
        this SinkSharpBuilder builder,
        out DashboardSink sink,
        LogLevel minLevel,
        int bufferSize = 500)
    {
        var buffer = new LogBuffer(bufferSize);
        sink = new DashboardSink(buffer);
        return builder.WriteTo(sink, minLevel);
    }
}
