using System;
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

    /// <summary>
    /// Adds the SinkSharp request-logging middleware to the pipeline. Logs one structured
    /// summary line per request (method, path, status code, elapsed time).
    ///
    /// <code>
    /// app.UseSinkSharpRequestLogging(opts =>
    /// {
    ///     opts.EnrichDiagnosticContext = (diag, httpCtx) =>
    ///     {
    ///         diag.Set("UserAgent", httpCtx.Request.Headers.UserAgent.ToString());
    ///     };
    /// });
    /// </code>
    /// </summary>
    public static IApplicationBuilder UseSinkSharpRequestLogging(
        this IApplicationBuilder app,
        Action<SinkSharpRequestLoggingOptions>? configure = null)
    {
        var options = new SinkSharpRequestLoggingOptions();
        configure?.Invoke(options);
        return app.UseMiddleware<SinkSharpRequestLoggingMiddleware>(options);
    }
}
