using Microsoft.AspNetCore.Http;
using SinkSharp.Core.Enrichers;

namespace SinkSharp.Core.Middleware;

/// <summary>
/// ASP.NET Core middleware that handles the full X-Correlation-Id lifecycle:
/// <list type="number">
///   <item>Reads <c>X-Correlation-Id</c> from the incoming request header.</item>
///   <item>Generates a short GUID if the header is absent.</item>
///   <item>Sets <see cref="CorrelationContext.Current"/> so every log event in this request is stamped.</item>
///   <item>Writes the correlation ID to the outgoing <c>X-Correlation-Id</c> response header.</item>
///   <item>Cleans up <see cref="CorrelationContext.Current"/> after the request completes.</item>
/// </list>
///
/// Usage — replaces the manual middleware block in every app:
/// <code>
/// app.UseSinkSharp();   // one line does everything
/// </code>
///
/// Equivalent manual setup (what this replaces):
/// <code>
/// app.Use(async (ctx, next) =>
/// {
///     var id = ctx.Request.Headers["X-Correlation-Id"].FirstOrDefault()
///                ?? Guid.NewGuid().ToString("N")[..12];
///     using var _ = CorrelationContext.Use(id);
///     ctx.Response.Headers["X-Correlation-Id"] = id;
///     await next();
/// });
/// </code>
/// </summary>
public sealed class SinkSharpCorrelationMiddleware
{
    private const string CorrelationHeader = "X-Correlation-Id";
    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware. Called by the ASP.NET Core pipeline.</summary>
    public SinkSharpCorrelationMiddleware(RequestDelegate next) => _next = next;

    /// <summary>Processes the request.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        // 1. Read from incoming header or generate a new short ID
        var correlationId = context.Request.Headers[CorrelationHeader].FirstOrDefault()
                            ?? Guid.NewGuid().ToString("N")[..12];

        // 2. Set on AsyncLocal — flows through all await continuations in this request
        using var _ = CorrelationContext.Use(correlationId);

        // 3. Echo back to caller via response header (set before headers are sent)
        context.Response.OnStarting(() =>
        {
            if (!context.Response.Headers.ContainsKey(CorrelationHeader))
                context.Response.Headers[CorrelationHeader] = correlationId;
            return Task.CompletedTask;
        });

        await _next(context);
    }
}
