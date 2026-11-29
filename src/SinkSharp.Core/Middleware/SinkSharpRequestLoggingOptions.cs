using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Middleware;

/// <summary>
/// Options for <see cref="ApplicationBuilderExtensions.UseSinkSharpRequestLogging"/>.
/// </summary>
public sealed class SinkSharpRequestLoggingOptions
{
    /// <summary>
    /// Template for the one summary line logged per request. Supports the named
    /// properties <c>{RequestMethod}</c>, <c>{RequestPath}</c>, <c>{StatusCode}</c>,
    /// and <c>{ElapsedMs}</c>, substituted positionally in that order.
    /// </summary>
    public string MessageTemplate { get; set; } =
        "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {ElapsedMs}ms";

    /// <summary>
    /// Picks the <see cref="LogLevel"/> for the summary line. Default: <see cref="LogLevel.Error"/>
    /// if an exception was thrown or the response status is 500 or above, otherwise
    /// <see cref="LogLevel.Information"/>.
    /// </summary>
    public Func<HttpContext, double, Exception?, LogLevel> GetLevel { get; set; } = DefaultGetLevel;

    /// <summary>
    /// Optional callback to attach extra, one-off properties to just the summary log event
    /// (e.g. trace ID, user agent) without writing a dedicated enricher for them.
    /// </summary>
    public Action<IDiagnosticContext, HttpContext>? EnrichDiagnosticContext { get; set; }

    /// <summary>
    /// When true, the logged <c>RequestPath</c> includes the query string. Default: false.
    /// </summary>
    public bool IncludeQueryInRequestPath { get; set; }

    private static LogLevel DefaultGetLevel(HttpContext context, double elapsedMs, Exception? exception)
        => exception is not null || context.Response.StatusCode >= 500
            ? LogLevel.Error
            : LogLevel.Information;
}
