using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Configuration;

/// <summary>
/// Reads minimum-level settings from <see cref="IConfiguration"/> — the one piece
/// of config-driven logging most apps actually reach for: turning down framework
/// noise (<c>Microsoft</c>, <c>System</c>) and bumping one noisy category to
/// Debug, all without a redeploy.
///
/// This intentionally does NOT attempt a full
/// <c>WriteTo</c>/<c>Enrich</c>/<c>Sampling</c> config surface — sinks and
/// enrichers are still wired up in code via <see cref="SinkSharpBuilder"/>'s
/// fluent API. Config-driven level control covers the part of this that the
/// large majority of users actually need day to day (changing log verbosity
/// per environment or per deployment, without a rebuild); the rest stays
/// explicit and discoverable in code.
/// </summary>
public static class SinkSharpConfigurationExtensions
{
    /// <summary>
    /// Applies <c>MinimumLevel:Default</c> and <c>MinimumLevel:Override</c> from a
    /// configuration section (default name <c>"SinkSharp"</c>):
    ///
    /// <code>
    /// {
    ///   "SinkSharp": {
    ///     "MinimumLevel": {
    ///       "Default": "Information",
    ///       "Override": {
    ///         "Microsoft": "Warning",
    ///         "MyApp.Orders": "Debug"
    ///       }
    ///     }
    ///   }
    /// }
    /// </code>
    ///
    /// Level names match <see cref="LogLevel"/>'s own member names
    /// (<c>Trace</c>, <c>Debug</c>, <c>Information</c>, <c>Warning</c>,
    /// <c>Error</c>, <c>Critical</c>, <c>None</c>) — note that <c>Verbose</c>
    /// and <c>Fatal</c> don't exist here; use <c>Trace</c> and <c>Critical</c>.
    ///
    /// Call this before any other builder configuration that should win over the
    /// config file (e.g. a later explicit <c>.MinimumLevelFor(...)</c> call still
    /// overrides what was read from configuration, since both just set the same
    /// dictionary entry).
    /// </summary>
    /// <param name="builder">The builder to configure.</param>
    /// <param name="configuration">The configuration root or section to read from.</param>
    /// <param name="sectionName">
    /// The top-level section name to read under. Defaults to <c>"SinkSharp"</c>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// A level value under <c>MinimumLevel:Default</c> or
    /// <c>MinimumLevel:Override</c> isn't a valid <see cref="LogLevel"/> name.
    /// The message lists the valid names, since a silently-ignored typo in a
    /// config file is much harder to notice than a startup failure.
    /// </exception>
    public static SinkSharpBuilder ReadFrom(
        this SinkSharpBuilder builder,
        IConfiguration configuration,
        string sectionName = "SinkSharp")
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        var minimumLevelSection = configuration.GetSection(sectionName).GetSection("MinimumLevel");

        var defaultValue = minimumLevelSection["Default"];
        if (!string.IsNullOrEmpty(defaultValue))
            builder.MinimumLevel(ParseLevel(defaultValue, sectionName, "Default"));

        foreach (var overrideEntry in minimumLevelSection.GetSection("Override").GetChildren())
        {
            if (string.IsNullOrEmpty(overrideEntry.Value))
                continue;

            builder.MinimumLevelFor(
                overrideEntry.Key,
                ParseLevel(overrideEntry.Value, sectionName, $"Override:{overrideEntry.Key}"));
        }

        return builder;
    }

    private static LogLevel ParseLevel(string value, string sectionName, string path)
    {
        if (Enum.TryParse<LogLevel>(value, ignoreCase: true, out var level)
            && Enum.IsDefined(level))
        {
            return level;
        }

        throw new InvalidOperationException(
            $"SinkSharp configuration error at \"{sectionName}:MinimumLevel:{path}\": " +
            $"\"{value}\" is not a valid log level. Valid values: " +
            string.Join(", ", Enum.GetNames<LogLevel>()) + ".");
    }
}
