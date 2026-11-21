using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// <see cref="SinkSharpLoggerFactory"/>'s dynamic runtime level
/// (<c>SetGlobalLevel</c>/<c>GetGlobalLevel</c>) is process-wide mutable state. xUnit runs
/// different test classes in parallel by default (each class is its own collection unless
/// grouped), so <see cref="DynamicLevelTests"/> setting the global level to <c>Debug</c> for
/// the duration of one of its tests could race with <see cref="SinkSharpBuilderTests"/>
/// asserting that its own, stricter <c>MinimumLevel</c> is enforced — each class's
/// constructor/<c>Dispose</c> reset only protects against sequential leakage between tests,
/// not a true concurrent collision on another thread.
///
/// Grouping both classes into this named collection stops xUnit from ever running their tests
/// at the same time as each other, while leaving them free to run in parallel with every other
/// (unrelated) test class in the suite.
/// </summary>
[CollectionDefinition("GlobalLevel", DisableParallelization = true)]
public sealed class GlobalLevelTestCollection
{
}
