using Microsoft.AspNetCore.Http;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Stamps authenticated user identity from <see cref="HttpContext.User"/> on every log event.
/// Only adds claims that are actually present — safe for anonymous and unauthenticated requests
/// (no exception, no properties added if the user is not authenticated).
///
/// Default claims stamped: <c>UserId</c> (sub), <c>UserName</c> (name), <c>UserRole</c> (role).
/// Use the overload to specify exactly which claim types to capture.
///
/// Registration:
/// <code>
/// builder.Services.AddHttpContextAccessor();
/// builder.Services.AddSinkSharp(options => options
///     .WithUserContext()                                              // default: sub, name, role
///     .WithUserContext(claims: new[] { "sub", "email", "role" })     // custom claims
///     ...);
/// </code>
/// </summary>
public sealed class UserContextEnricher : IEnricher
{
    /// <summary>Default claim types stamped when none are specified.</summary>
    public static readonly string[] DefaultClaims = ["sub", "name", "role"];

    // Property names that map to claim types (parallel to _claimTypes)
    private static readonly Dictionary<string, string> DefaultPropNames = new()
    {
        ["sub"]  = "UserId",
        ["name"] = "UserName",
        ["role"] = "UserRole",
    };

    private readonly IHttpContextAccessor _accessor;
    private readonly (string ClaimType, string PropName)[] _claims;

    /// <summary>Creates a <see cref="UserContextEnricher"/> with default claims (sub, name, role).</summary>
    public UserContextEnricher(IHttpContextAccessor accessor)
        : this(accessor, DefaultClaims) { }

    /// <summary>
    /// Creates a <see cref="UserContextEnricher"/> that stamps the specified claim types.
    /// The property name is derived from the claim type: <c>sub → UserId</c>,
    /// <c>name → UserName</c>, <c>role → UserRole</c>; others use the claim type as-is.
    /// </summary>
    public UserContextEnricher(IHttpContextAccessor accessor, string[] claimTypes)
    {
        _accessor = accessor;
        _claims   = claimTypes
            .Select(ct => (ct, DefaultPropNames.GetValueOrDefault(ct, ct)))
            .ToArray();
    }

    /// <inheritdoc/>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        // Guard 1: no HTTP context (background jobs, console apps, non-request paths)
        var ctx = _accessor.HttpContext;
        if (ctx is null) return;

        // Guard 2: user not authenticated (anonymous endpoints, pre-auth middleware)
        // IsAuthenticated is false for anonymous, guest, or challenge-redirected requests.
        // We intentionally skip rather than throw — unauthenticated logs are fine, just unlabelled.
        var user = ctx.User;
        if (user.Identity?.IsAuthenticated != true) return;

        // Stamp each requested claim — skip if the claim is missing from this principal,
        // or if a prior enricher already set this property (TryAdd semantics).
        foreach (var (claimType, propName) in _claims)
        {
            var value = user.FindFirst(claimType)?.Value;
            if (value is not null && !logEvent.Properties.ContainsKey(propName))
                bag.AddOrUpdate(propName, value);
        }
    }
}
