namespace SinkSharp.Sinks.Dashboard;

/// <summary>
/// Holds the configured access token for the dashboard.
/// Registered as a singleton — shared between the hub, stats endpoint,
/// and the middleware. Null when <see cref="DashboardOptions.UseToken"/> is not
/// configured (open access — all connections accepted).
/// </summary>
public sealed class DashboardTokenStore
{
    /// <summary>
    /// The configured access token, or <c>null</c> when token auth is disabled.
    /// </summary>
    public string? Token { get; }

    /// <summary>
    /// <c>true</c> when a token has been configured via <see cref="DashboardOptions.UseToken"/>;
    /// <c>false</c> when the dashboard is open (no token required).
    /// </summary>
    public bool IsEnabled => Token is not null;

    /// <summary>
    /// Creates a <see cref="DashboardTokenStore"/> with the given token.
    /// Pass <c>null</c> to disable token authentication (open access).
    /// </summary>
    /// <param name="token">
    /// The shared access token, or <c>null</c> for open access.
    /// Store production tokens in configuration — not in source code.
    /// </param>
    public DashboardTokenStore(string? token) => Token = token;

    /// <summary>
    /// Returns <c>true</c> when token auth is disabled (open access)
    /// OR when the provided token exactly matches the configured token.
    /// Returns <c>false</c> when auth is enabled but the token is null, empty, or wrong.
    /// </summary>
    /// <param name="token">The token supplied by the connecting client.</param>
    public bool IsValid(string? token)
        => !IsEnabled || (token is not null && token == Token);
}
