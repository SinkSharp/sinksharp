using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Middleware;

/// <summary>
/// ASP.NET Core middleware that logs one structured summary line per request
/// (method, path, status code, elapsed time), instead of relying on whatever
/// ad-hoc logging individual endpoints happen to include.
///
/// Usage:
/// <code>
/// app.UseSinkSharpRequestLogging(opts =>
/// {
///     opts.EnrichDiagnosticContext = (diag, httpCtx) =>
///     {
///         diag.Set("TraceId", httpCtx.TraceIdentifier);
///         diag.Set("UserAgent", httpCtx.Request.Headers.UserAgent.ToString());
///     };
/// });
/// </code>
///
/// The summary line is logged in a <c>finally</c> block, so it is emitted even when
/// the request pipeline throws — the exception is then attached to the log event and
/// also rethrown so downstream exception handling (e.g. a global error handler) still runs.
/// </summary>
public sealed class SinkSharpRequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly SinkSharpRequestLoggingOptions _options;
    private readonly ILogger _logger;

    /// <summary>Creates the middleware. Called by the ASP.NET Core pipeline.</summary>
    public SinkSharpRequestLoggingMiddleware(
        RequestDelegate next,
        SinkSharpRequestLoggingOptions options,
        ILoggerFactory loggerFactory)
    {
        _next = next;
        _options = options;
        _logger = loggerFactory.CreateLogger("SinkSharp.RequestLogging");
    }

    /// <summary>Processes the request.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var sw = Stopwatch.StartNew();
        Exception? exception = null;

        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            sw.Stop();
            WriteSummary(context, sw.Elapsed.TotalMilliseconds, exception);
        }
    }

    private void WriteSummary(HttpContext context, double elapsedMs, Exception? exception)
    {
        var level = _options.GetLevel(context, elapsedMs, exception);
        if (!_logger.IsEnabled(level)) return;

        var path = _options.IncludeQueryInRequestPath && context.Request.QueryString.HasValue
            ? context.Request.Path + context.Request.QueryString.Value
            : context.Request.Path.Value ?? string.Empty;

        // Collect any extra one-off properties from the diagnostic-context callback.
        // Pushed via the existing BeginScope/PushProperty mechanism so they land on
        // this one log event only — the scope is disposed right after the call below.
        IDisposable? scope = null;
        if (_options.EnrichDiagnosticContext is not null)
        {
            var diag = new DiagnosticContext();
            _options.EnrichDiagnosticContext(diag, context);
            if (diag.Properties is { Count: > 0 } props)
                scope = _logger.BeginScope(props);
        }

        try
        {
            _logger.Log(
                level,
                exception,
                _options.MessageTemplate,
                context.Request.Method,
                path,
                context.Response.StatusCode,
                elapsedMs);
        }
        finally
        {
            scope?.Dispose();
        }
    }
}
