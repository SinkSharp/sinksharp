using SinkSharp.Core.Abstractions;

namespace SinkSharp.Core.Enrichers;

/// <summary>
/// Stamps <c>MachineName</c> from <see cref="Environment.MachineName"/> on every log event.
/// The machine name is read once at startup — zero runtime cost per event.
///
/// Use this when you want just the machine name without the full
/// <see cref="EnvironmentEnricher"/> (AppName + Environment + MachineName).
/// Useful in containerised environments where you want the pod hostname only.
///
/// <code>
/// .WithMachineName()
/// </code>
/// </summary>
public sealed class MachineNameEnricher : IEnricher
{
    private readonly string _machineName = Environment.MachineName;

    /// <inheritdoc/>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
        => bag.AddOrUpdate("MachineName", _machineName);
}
