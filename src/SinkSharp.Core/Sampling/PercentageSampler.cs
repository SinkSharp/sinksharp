using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Sampling;

/// <summary>
/// Samples log events by keeping a configurable percentage per level.
/// Uses <see cref="Random.Shared"/> (thread-safe, lock-free on .NET 6+) — ~2 ns overhead per call.
///
/// <code>
/// // Keep 10% of Debug, 50% of Info, 100% of all others
/// .WithSampling(new SamplingOptions
/// {
///     [LogLevel.Debug]       = 0.10,
///     [LogLevel.Information] = 0.50,
/// })
///
/// // Simpler single-level overload:
/// .WithSampling(rate: 0.10, maxLevel: LogLevel.Debug)
/// </code>
///
/// Warning, Error, and Critical events are never passed to <see cref="ShouldSample"/>
/// by <see cref="SinkSharpLogger"/> — they always reach the pipeline.
/// </summary>
public sealed class PercentageSampler : ISampler
{
    // Indexed by LogLevel value (0=Trace…5=Critical) — fast O(1) lookup
    private readonly double[] _rates;

    /// <summary>
    /// Creates a sampler from a <see cref="SamplingOptions"/> dictionary.
    /// Any level not in the dictionary keeps 100% of events (rate = 1.0).
    /// </summary>
    public PercentageSampler(SamplingOptions options)
    {
        _rates = new double[6]; // LogLevel.Trace=0 … LogLevel.Critical=5
        for (var i = 0; i < _rates.Length; i++) _rates[i] = 1.0; // default: keep all

        foreach (var (level, rate) in options)
        {
            var idx = (int)level;
            if (idx < 0 || idx >= _rates.Length)
                throw new ArgumentOutOfRangeException(nameof(options),
                    $"LogLevel.{level} is not a valid sample target.");
            if (rate < 0 || rate > 1)
                throw new ArgumentOutOfRangeException(nameof(options),
                    $"Sample rate for LogLevel.{level} must be between 0.0 and 1.0.");
            _rates[idx] = rate;
        }
    }

    /// <summary>
    /// Creates a sampler that keeps <paramref name="rate"/> fraction of events
    /// at or below <paramref name="maxLevel"/>, and 100% of events above it.
    /// </summary>
    /// <param name="rate">Fraction to keep, e.g. 0.10 = keep 10%.</param>
    /// <param name="maxLevel">Highest level to apply sampling to (inclusive).</param>
    public PercentageSampler(double rate, LogLevel maxLevel)
    {
        if (rate < 0 || rate > 1)
            throw new ArgumentOutOfRangeException(nameof(rate), "Must be 0.0–1.0.");

        _rates = new double[6];
        for (var i = 0; i < _rates.Length; i++)
            _rates[i] = (LogLevel)i <= maxLevel ? rate : 1.0;
    }

    /// <inheritdoc/>
    public bool ShouldSample(LogLevel level, string category)
    {
        var idx  = (int)level;
        var rate = (idx >= 0 && idx < _rates.Length) ? _rates[idx] : 1.0;
        // rate == 1.0 fast path — no RNG needed
        if (rate >= 1.0) return true;
        // rate == 0.0 fast path — always drop
        if (rate <= 0.0) return false;
        return Random.Shared.NextDouble() < rate;
    }
}

/// <summary>
/// Dictionary of <see cref="LogLevel"/> → keep rate (0.0–1.0) for <see cref="PercentageSampler"/>.
/// </summary>
public sealed class SamplingOptions : Dictionary<LogLevel, double> { }
