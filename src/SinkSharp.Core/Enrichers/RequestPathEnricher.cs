using Microsoft.AspNetCore.Http;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Stamps <c>HttpMethod</c> and <c>RequestPath</c> from the current HTTP request
/// on every log event. Reads <see cref="HttpContext.Request"/> on the caller thread
/// via <see cref="IHttpContextAccessor"/> — safe, same pattern as
/// <see cref="RequestIdEnricher"/>.
///
/// Invaluable for correlating log events to specific API routes without
/// adding the path to every individual log call manually.
///
/// Web API / Minimal API only. Silently skips when <c>HttpContext</c> is null
/// (Worker Service, Console App, background jobs — no crash, no properties added).
///
/// <code>
/// builder.Services.AddHttpContextAccessor();
/// builder.Services.AddSinkSharp(options => options
///     .WithRequestPath(accessor));
/// // or via DI helper:
/// builder.Services.AddSinkSharpRequestPath();
/// </code>
///
/// Properties added per event:
/// <list type="bullet">
///   <item><c>HttpMethod</c>  — GET, POST, PUT, DELETE …</item>
///   <item><c>RequestPath</c> — /api/orders/42</item>
/// </list>
/// </summary>
public sealed class RequestPathEnricher : IEnricher
{
    private readonly IHttpContextAccessor _accessor;

    /// <summary>Creates a <see cref="RequestPathEnricher"/>.</summary>
    public RequestPathEnricher(IHttpContextAccessor accessor)
        => _accessor = accessor;

    /// <inheritdoc/>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        var ctx = _accessor.HttpContext;
        if (ctx is null) return;

        var method = ctx.Request.Method;
        var path   = ctx.Request.Path.Value;

        if (method is not null) bag.AddOrUpdate("HttpMethod",   method);
        if (path   is not null) bag.AddOrUpdate("RequestPath",  path);
    }
}
