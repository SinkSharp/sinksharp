using Microsoft.Extensions.Logging;
using SinkSharp.Core;

namespace SinkSharp.Alerting;

/// <summary>
/// A threshold-based condition evaluated against every event an <see cref="AlertingSink"/> sees.
/// When <see cref="Predicate"/> has matched <see cref="Threshold"/> times within a trailing
/// <see cref="Window"/>, the rule fires one alert through the sink's delivery sink, then enters
/// <see cref="Cooldown"/> before it can fire again.
/// </summary>
/// <remarks>
/// This is a count-over-time rule, not a per-event filter — a per-sink minimum level (e.g.
/// <c>WriteTo(slackSink, LogLevel.Error)</c>) already covers "notify me about every error."
/// <see cref="AlertRule"/> is for "notify me once when errors start spiking," which needs state
/// across events that a single sink's <c>EmitAsync</c> call doesn't have on its own.
/// </remarks>
public sealed class AlertRule
{
    /// <summary>
    /// Short, unique (within one <see cref="AlertingSink"/>) name for this rule. Included in the
    /// alert message so the delivered notification says which rule fired.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Which events count toward this rule. Defaults to <c>Error</c> and <c>Critical</c> events.
    /// Evaluated on every event the sink receives, so keep it cheap — it runs on the hot path.
    /// </summary>
    public Func<LogEvent, bool> Predicate { get; init; } = static e => e.Level >= LogLevel.Error;

    /// <summary>Number of matching events, within <see cref="Window"/>, that fires the alert.</summary>
    public int Threshold { get; init; } = 5;

    /// <summary>Trailing time span the matching-event count is measured over.</summary>
    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Minimum time after firing before this rule can fire again. Prevents a sustained spike
    /// from sending a fresh alert on every single matching event once the threshold is crossed.
    /// </summary>
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromMinutes(15);
}
