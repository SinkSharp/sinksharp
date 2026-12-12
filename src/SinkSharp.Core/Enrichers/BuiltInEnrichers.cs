using System.Text.RegularExpressions;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Propagates CorrelationId from AsyncLocal context.
/// Only adds the property if a correlation ID is actively set via CorrelationContext.Use().
/// Does NOT generate a random ID — that would make every log event look correlated.
/// </summary>
public sealed class CorrelationIdEnricher : IEnricher
{
    /// <summary>
    /// 
    /// </summary>
    /// <param name="logEvent"></param>
    /// <param name="bag"></param>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        // FIX: only add if explicitly set — don't generate random Guids
        var id = CorrelationContext.Current;
        if (id is not null)
            bag.AddOrUpdate("CorrelationId", id);
    }
}

/// <summary>Holder for the ambient correlation ID (set it in middleware).</summary>
public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> _id = new();
    /// <summary>
    /// 
    /// </summary>
    public static string? Current
    {
        get => _id.Value;
        set => _id.Value = value;
    }

    /// <summary>Use in ASP.NET middleware to auto-capture X-Correlation-Id.</summary>
    public static IDisposable Use(string correlationId)
    {
        var previous = _id.Value;
        _id.Value = correlationId;
        return new Disposable(() => _id.Value = previous);
    }

    private sealed class Disposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}

/// <summary>Adds machine name, app name, and environment tag to every event.</summary>
public sealed class EnvironmentEnricher : IEnricher
{
    private readonly string _appName;
    private readonly string _environment;
    private readonly string _machineName = Environment.MachineName;

    /// <summary>Creates an <see cref="EnvironmentEnricher"/> with fixed app and environment labels.</summary>
    /// <param name="appName">Application name added as <c>AppName</c>.</param>
    /// <param name="environment">Environment name added as <c>Environment</c>.</param>
    public EnvironmentEnricher(string appName, string environment)
    {
        _appName     = appName;
        _environment = environment;
    }

    /// <summary>Adds AppName, Environment, and MachineName to the event.</summary>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        bag.AddOrUpdate("AppName",     _appName);
        bag.AddOrUpdate("Environment", _environment);
        bag.AddOrUpdate("MachineName", _machineName);
    }
}

/// <summary>
/// Scans all string properties for PII patterns and masks them before any sink writes.
/// Note: masking runs during Enrich, before Format. The pipeline also masks
/// RenderedMessage after formatting is complete.
/// Patterns: email, phone, credit card, SSN.
/// </summary>
public sealed class PiiMaskingEnricher : IEnricher
{
    private static readonly (Regex Pattern, string Mask)[] Rules =
    [
        (new Regex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
            RegexOptions.Compiled), "***@***.***"),
        (new Regex(@"\b\d{4}[- ]?\d{4}[- ]?\d{4}[- ]?\d{4}\b",
            RegexOptions.Compiled), "****-****-****-****"),
        (new Regex(@"\b\d{3}-\d{2}-\d{4}\b",
            RegexOptions.Compiled), "***-**-****"),
        (new Regex(@"(?<!\d)(\+?1[-.\s]?)?\(?\d{3}\)?[-.\s]?\d{3}[-.\s]?\d{4}(?!\d)",
            RegexOptions.Compiled), "***-***-****"),
    ];

    /// <summary>
    /// Matches GUIDs (8-4-4-4-12 hex) and other hex identifiers (trace IDs, span IDs,
    /// correlation IDs, etc. — any run of 8+ hex characters containing at least one
    /// A-F letter). These are protected from the decimal-only rules above before they
    /// run: a GUID or hex trace/span ID frequently contains a run of pure decimal
    /// digits long enough to accidentally match the phone/SSN/credit-card shape, since
    /// those patterns' separators between digit groups are optional and don't require
    /// an actual hyphen to be present. A purely-numeric hex ID (no A-F letters at all)
    /// is a rare coincidence this guard can't distinguish from a real number and is
    /// not specifically protected.
    /// </summary>
    private static readonly Regex HexIdToken = new(
        @"\b(?:[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}" +
        @"|(?=[0-9A-Fa-f]*[A-Fa-f])[0-9A-Fa-f]{8,})\b",
        RegexOptions.Compiled);

    /// <summary>
    ///
    /// </summary>
    /// <param name="logEvent"></param>
    /// <param name="bag"></param>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        // Mask all string property values
        foreach (var key in logEvent.Properties.Keys.ToList())
        {
            if (logEvent.Properties[key] is string str)
                logEvent.Properties[key] = Mask(str);
        }

        // Also mask the message template so literals with embedded PII are safe
        // RenderedMessage is masked after Format() in LogPipeline
    }

    /// <summary>Masks PII patterns in a raw string. Can be called independently.</summary>
    public static string Mask(string input)
    {
        // Protect GUIDs and hex trace/span/correlation IDs before running the
        // decimal-only rules below, so they don't get partially overwritten by the
        // phone/SSN/credit-card patterns (see HexIdToken's doc comment for why).
        List<string>? protectedTokens = null;
        input = HexIdToken.Replace(input, m =>
        {
            protectedTokens ??= [];
            protectedTokens.Add(m.Value);
            return $"\u0000HEXID{protectedTokens.Count - 1}\u0000";
        });

        foreach (var (pattern, mask) in Rules)
            input = pattern.Replace(input, mask);

        if (protectedTokens is not null)
        {
            for (var i = 0; i < protectedTokens.Count; i++)
                input = input.Replace($"\u0000HEXID{i}\u0000", protectedTokens[i]);
        }

        return input;
    }
}
