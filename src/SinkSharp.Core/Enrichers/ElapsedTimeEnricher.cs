using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Stamps <c>ElapsedMs</c> — elapsed milliseconds since the current HTTP request started —
/// on every log event. The stopwatch is started by <c>app.UseSinkSharp()</c> middleware
/// at request entry and stored in <see cref="HttpContext.Items"/>.
///
/// Every log event within a request automatically carries how long the request had been
/// running at the exact moment it was written. No arithmetic across timestamps needed.
///
/// Web API / Minimal API only (requires <c>app.UseSinkSharp()</c> in the pipeline).
/// Silently skips when <c>HttpContext</c> is null or the stopwatch is absent.
///
/// <code>
/// // Register:
/// builder.Services.AddHttpContextAccessor();
/// builder.Services.AddSinkSharp(options => options
///     .WithElapsedTime(accessor));
/// // or via DI helper:
/// builder.Services.AddSinkSharpElapsedTime();
///
/// // Enable the stopwatch in the pipeline (UseSinkSharp handles it):
/// app.UseSinkSharp();
/// </code>
///
/// Result — every log event carries:
/// <code>
/// ElapsedMs=0    // first event — request just entered the pipeline
/// ElapsedMs=43   // 43ms into the request
/// ElapsedMs=891  // 891ms — easy to spot the slow step without arithmetic
/// </code>
/// </summary>
public sealed class ElapsedTimeEnricher : IEnricher
{
    /// <summary>Key used to store the <see cref="Stopwatch"/> in <see cref="HttpContext.Items"/>.</summary>
    /// <summary>Key used to store the <see cref="Stopwatch"/> in <see cref="HttpContext.Items"/>. Set by <c>app.UseSinkSharp()</c>.</summary>
    public const string StopwatchKey = "__ss_elapsed_sw";

    private readonly IHttpContextAccessor _accessor;

    /// <summary>Creates an <see cref="ElapsedTimeEnricher"/>.</summary>
    public ElapsedTimeEnricher(IHttpContextAccessor accessor)
        => _accessor = accessor;

    /// <inheritdoc/>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        var ctx = _accessor.HttpContext;
        if (ctx is null) return;

        if (ctx.Items.TryGetValue(StopwatchKey, out var obj) && obj is Stopwatch sw)
            bag.AddOrUpdate("ElapsedMs", sw.ElapsedMilliseconds);
    }
}
