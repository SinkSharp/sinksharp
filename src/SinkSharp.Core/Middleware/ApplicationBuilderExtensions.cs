using Microsoft.AspNetCore.Builder;

namespace SinkSharp.Core.Middleware;

/// <summary>
/// Extension methods for <see cref="IApplicationBuilder"/> that register SinkSharp middleware.
/// </summary>
public static class ApplicationBuilderExtensions
{
    /// <summary>
    /// Adds the SinkSharp correlation middleware to the pipeline.
    /// Handles X-Correlation-Id for every request — reads from header, generates if missing,
    /// propagates via <see cref="SinkSharp.Core.Enrichers.CorrelationContext"/>,
    /// and echoes back in the response header.
    ///
    /// <code>
    /// app.UseSinkSharp();
    /// </code>
    /// </summary>
    public static IApplicationBuilder UseSinkSharp(this IApplicationBuilder app)
        => app.UseMiddleware<SinkSharpCorrelationMiddleware>();
}
