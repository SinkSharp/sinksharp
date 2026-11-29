namespace SinkSharp.Core.Middleware;

/// <summary>
/// Collects extra, one-off properties to attach to a single request-logging summary
/// event — without writing a dedicated <see cref="Abstractions.IEnricher"/> for them.
/// Passed to <see cref="SinkSharpRequestLoggingOptions.EnrichDiagnosticContext"/>.
///
/// <code>
/// opts.EnrichDiagnosticContext = (diag, httpCtx) =>
/// {
///     diag.Set("TraceId", httpCtx.TraceIdentifier);
///     diag.Set("UserAgent", httpCtx.Request.Headers.UserAgent.ToString());
/// };
/// </code>
/// </summary>
public interface IDiagnosticContext
{
    /// <summary>Adds or overwrites a property that will be attached to the request-summary log event.</summary>
    void Set(string propertyName, object? value);
}

internal sealed class DiagnosticContext : IDiagnosticContext
{
    private Dictionary<string, object?>? _properties;

    public void Set(string propertyName, object? value)
        => (_properties ??= new Dictionary<string, object?>())[propertyName] = value;

    /// <summary>Null when nothing was set — avoids allocating a scope for the common case.</summary>
    public IReadOnlyDictionary<string, object?>? Properties => _properties;
}
