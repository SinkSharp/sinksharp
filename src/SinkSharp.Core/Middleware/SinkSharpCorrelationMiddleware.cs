using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using SinkSharp.Core.Enrichers;

namespace SinkSharp.Core.Middleware;

/// <summary>
/// ASP.NET Core middleware that handles all per-request SinkSharp concerns in one call:
/// <list type="number">
///   <item>Reads <c>X-Correlation-Id</c> from the incoming request header.</item>
///   <item>Generates a 12-char GUID if the header is absent.</item>
///   <item>Sets <see cref="CorrelationContext.Current"/> so every log event in this request is stamped.</item>
///   <item>Writes the correlation ID to the outgoing <c>X-Correlation-Id</c> response header.</item>
///   <item>Starts a <see cref="Stopwatch"/> in <see cref="HttpContext.Items"/> for <see cref="ElapsedTimeEnricher"/>.</item>
///   <item>Cleans up after the request completes.</item>
/// </list>
///
/// Usage:
/// <code>
/// app.UseSinkSharp();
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

        // 3. Start stopwatch for WithElapsedTime() — stored in HttpContext.Items
        //    ElapsedTimeEnricher reads it on the caller thread for each log event.
        context.Items[ElapsedTimeEnricher.StopwatchKey] = Stopwatch.StartNew();

        // 4. Echo correlation ID back to caller via response header
        context.Response.OnStarting(() =>
        {
            if (!context.Response.Headers.ContainsKey(CorrelationHeader))
                context.Response.Headers[CorrelationHeader] = correlationId;
            return Task.CompletedTask;
        });

        await _next(context);
    }
}
