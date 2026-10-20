using Microsoft.AspNetCore.Http;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Stamps <c>RequestId</c> from <see cref="HttpContext.TraceIdentifier"/> on every log event.
/// Captures the value on the caller thread (HttpContext is not safe to read on the drainer thread).
/// Works alongside <see cref="CorrelationIdEnricher"/> — both properties coexist on the same event.
///
/// Registration:
/// <code>
/// builder.Services.AddHttpContextAccessor();
/// builder.Services.AddSinkSharp(options => options
///     .WithRequestId()
///     ...);
/// </code>
/// </summary>
public sealed class RequestIdEnricher : IEnricher
{
    private readonly IHttpContextAccessor _accessor;

    /// <summary>Creates a <see cref="RequestIdEnricher"/>. Requires <see cref="IHttpContextAccessor"/> from DI.</summary>
    public RequestIdEnricher(IHttpContextAccessor accessor)
        => _accessor = accessor;

    /// <inheritdoc/>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        // Read on the caller thread — HttpContext.TraceIdentifier is not thread-safe
        // to access on the background drainer thread.
        var requestId = _accessor.HttpContext?.TraceIdentifier;
        if (requestId is not null)
            bag.AddOrUpdate("RequestId", requestId);
    }
}
