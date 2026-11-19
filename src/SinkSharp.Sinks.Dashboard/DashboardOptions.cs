using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Configuration options for the SinkSharp dashboard endpoints.
/// Passed to <see cref="DashboardMiddlewareExtensions.UseSinkSharpDashboard"/>.
/// </summary>
public sealed class DashboardOptions
{
    internal string?   PolicyName       { get; private set; }
    internal bool      UseAuthorization { get; private set; }
    internal string[]  AllowedIpRanges  { get; private set; } = [];
    internal string?   BasicAuthUser    { get; private set; }
    internal string?   BasicAuthPassword{ get; private set; }
    internal string[]? _rolePolicy;
    internal Action<IEndpointConventionBuilder>? EndpointConfig { get; private set; }

    /// <summary>
    /// Requires any authenticated user to access the dashboard.
    /// Uses your application's existing authentication (JWT bearer, cookie,
    /// Windows auth — whatever you have in <c>AddAuthentication()</c>).
    /// Ensure <c>app.UseAuthentication()</c> and <c>app.UseAuthorization()</c>
    /// are called before <c>app.UseSinkSharpDashboard()</c>.
    /// </summary>
    public DashboardOptions RequireAuthorization()
    {
        UseAuthorization = true;
        PolicyName       = null;
        return this;
    }

    /// <summary>
    /// Requires a specific named authorization policy.
    /// Define the policy in <c>builder.Services.AddAuthorization(o => o.AddPolicy(...))</c>.
    /// This lets you plug in your own rules — role claims, tenant checks, custom assertions —
    /// without SinkSharp needing to know anything about your auth scheme.
    /// </summary>
    /// <param name="policyName">Named policy defined in <c>AddAuthorization()</c>.</param>
    public DashboardOptions RequireAuthorization(string policyName)
    {
        UseAuthorization = true;
        PolicyName       = policyName;
        return this;
    }

    /// <summary>
    /// Requires the user to have at least one of the specified roles.
    /// No need to define a named policy in <c>AddAuthorization()</c>.
    /// </summary>
    /// <param name="roles">Role names — user must have at least one.</param>
    public DashboardOptions RequireRole(params string[] roles)
    {
        UseAuthorization = true;
        _rolePolicy      = roles;
        return this;
    }

    /// <summary>
    /// Restricts access to requests from the specified IP addresses or CIDR ranges.
    /// No user authentication needed — useful for internal tools.
    /// Supports <c>"192.168.1.10"</c>, <c>"10.0.0.0/8"</c>, <c>"::1"</c>.
    /// </summary>
    /// <param name="ipRanges">IPs or CIDR ranges to allow. All others get 403.</param>
    public DashboardOptions AllowFrom(params string[] ipRanges)
    {
        AllowedIpRanges = ipRanges;
        return this;
    }

    /// <summary>
    /// Protects the dashboard with a shared password/token.
    /// Simple server-side string comparison — no JWT, no expiry, no user accounts.
    /// <para>
    /// The dashboard page always loads — no 401, no blocked page.
    /// Without the correct token the dashboard connects but shows no log events
    /// (the same "Waiting for log events..." state). This is intentional — the
    /// page stays open so the user can enter the token without a hard error.
    /// </para>
    /// <para>
    /// <b>Use this for:</b> local dev, internal tools, quick protection without
    /// setting up AddAuthentication(). For proper user-based auth use
    /// <see cref="RequireAuthorization(string)"/> with a named policy instead.
    /// </para>
    /// <para>
    /// <b>How it works:</b><br/>
    /// 1. User opens the dashboard — page loads normally.<br/>
    /// 2. Token input appears — user pastes the configured token.<br/>
    /// 3. Token saved in sessionStorage for the browser session.<br/>
    /// 4. Hub validates the token server-side on connect.<br/>
    /// 5. Correct token → events stream. Wrong token → silence.
    /// </para>
    /// </summary>
    /// <param name="token">
    /// The shared secret. Store in configuration — not in source code.
    /// Example: <c>builder.Configuration["Dashboard:AccessToken"]</c>
    /// </param>
    public DashboardOptions UseToken(string token)
    {
        _accessToken = token;
        return this;
    }

    internal string? _accessToken;

    /// <summary>
    /// Protects the dashboard with HTTP Basic authentication.
    /// Browser shows a native username/password prompt.
    /// No <c>AddAuthentication()</c> setup needed.
    /// Always use HTTPS in production — Basic auth sends credentials as Base64.
    /// </summary>
    /// <param name="username">Required username.</param>
    /// <param name="password">Required password.</param>
    public DashboardOptions UseBasicAuth(string username, string password)
    {
        BasicAuthUser     = username;
        BasicAuthPassword = password;
        return this;
    }

    /// <summary>
    /// Full control over dashboard endpoint configuration.
    /// The action is applied to all three endpoints (UI, hub, stats).
    /// Use this for custom policies, rate limiting, CORS, metadata, or any
    /// other ASP.NET endpoint configuration not covered by the other options.
    /// </summary>
    /// <param name="configure">Action applied to each <see cref="IEndpointConventionBuilder"/>.</param>
    public DashboardOptions ConfigureEndpoints(Action<IEndpointConventionBuilder> configure)
    {
        EndpointConfig = configure;
        return this;
    }

    internal bool IncludeOwnRequests { get; private set; }

    /// <summary>
    /// Show the dashboard's own traffic and the web server's connection plumbing in the dashboard.
    ///
    /// By default (1.1.0+) the dashboard leaves out, below Warning:
    /// request logs for its own endpoints (the page polls <c>/stats</c> every two seconds),
    /// and logs from SignalR, its connection layer, WebSockets and Kestrel connections —
    /// the transport that carries the dashboard itself.
    /// Warnings and errors are always shown, and other sinks (console, file, OpenTelemetry)
    /// are not affected either way.
    /// </summary>
    public DashboardOptions ShowDashboardRequests()
    {
        IncludeOwnRequests = true;
        return this;
    }

    internal int CatchUpIntervalMs { get; private set; } = 4000;
    internal int CatchUpCount      { get; private set; } = 200;

    /// <summary>
    /// Tunes how an open dashboard catches up on new events when it cannot receive them
    /// live. A Redis-backed SignalR group send fails the same way whether the viewer is
    /// on the same pod as the new event or a different one — "live" and "reachable" are
    /// really the same condition here — so while degraded, the dashboard polls
    /// <c>GET {dashboard}/history</c> instead of waiting for a manual refresh.
    /// Defaults: every 4 seconds, up to 200 events per poll. You are unlikely to need this —
    /// it only matters while the backplane or history store is down, which is already rare
    /// and self-healing.
    /// </summary>
    /// <param name="intervalMs">Milliseconds between polls while degraded. Minimum 1000.</param>
    /// <param name="count">Events requested per poll. 1–1000.</param>
    public DashboardOptions ConfigureCatchUpPolling(int intervalMs = 4000, int count = 200)
    {
        if (intervalMs < 1000)
            throw new ArgumentOutOfRangeException(nameof(intervalMs),
                "Must be at least 1000 ms — anything more frequent adds load for no real benefit.");
        if (count is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(count), "Must be between 1 and 1000.");

        CatchUpIntervalMs = intervalMs;
        CatchUpCount      = count;
        return this;
    }
}
