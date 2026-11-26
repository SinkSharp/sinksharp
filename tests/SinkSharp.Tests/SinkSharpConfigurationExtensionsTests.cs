using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Configuration;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for <see cref="SinkSharpConfigurationExtensions.ReadFrom"/> —
/// MinimumLevel:Default / MinimumLevel:Override binding from an
/// <see cref="IConfiguration"/> section.
/// </summary>
public sealed class SinkSharpConfigurationExtensionsTests
{
    private static IConfiguration BuildConfig(params (string Key, string? Value)[] entries)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(entries.Select(e => new KeyValuePair<string, string?>(e.Key, e.Value)))
            .Build();

    [Fact]
    public void ReadFrom_Default_SetsGlobalMinimumLevel()
    {
        var config = BuildConfig(("SinkSharp:MinimumLevel:Default", "Warning"));

        var builder = SinkSharpBuilder.Create().ReadFrom(config);

        builder.ResolveLevelForCategory("MyApp.Anything")
               .Should().Be(LogLevel.Warning);
    }

    [Fact]
    public void ReadFrom_Override_SetsCategoryLevel()
    {
        var config = BuildConfig(
            ("SinkSharp:MinimumLevel:Default", "Information"),
            ("SinkSharp:MinimumLevel:Override:Microsoft", "Warning"));

        var builder = SinkSharpBuilder.Create().ReadFrom(config);

        builder.ResolveLevelForCategory("Microsoft.AspNetCore")
               .Should().Be(LogLevel.Warning);
        builder.ResolveLevelForCategory("MyApp.Orders")
               .Should().Be(LogLevel.Information);
    }

    [Fact]
    public void ReadFrom_MultipleOverrides_AllApply()
    {
        var config = BuildConfig(
            ("SinkSharp:MinimumLevel:Default", "Information"),
            ("SinkSharp:MinimumLevel:Override:Microsoft", "Warning"),
            ("SinkSharp:MinimumLevel:Override:MyApp.Orders", "Debug"));

        var builder = SinkSharpBuilder.Create().ReadFrom(config);

        builder.ResolveLevelForCategory("Microsoft.AspNetCore").Should().Be(LogLevel.Warning);
        builder.ResolveLevelForCategory("MyApp.Orders.Service").Should().Be(LogLevel.Debug);
        builder.ResolveLevelForCategory("MyApp.Payments").Should().Be(LogLevel.Information);
    }

    [Fact]
    public void ReadFrom_CustomSectionName_ReadsThatSectionInstead()
    {
        var config = BuildConfig(("MyLogging:MinimumLevel:Default", "Error"));

        var builder = SinkSharpBuilder.Create().ReadFrom(config, sectionName: "MyLogging");

        builder.ResolveLevelForCategory("Anything").Should().Be(LogLevel.Error);
    }

    [Fact]
    public void ReadFrom_NoSinkSharpSection_LeavesDefaultsUnchanged()
    {
        // No "SinkSharp" key at all — ReadFrom should be a no-op, not throw.
        var config = BuildConfig(("SomeOtherSection:Key", "Value"));

        var builder = SinkSharpBuilder.Create().ReadFrom(config);

        builder.ResolveLevelForCategory("Anything").Should().Be(LogLevel.Information); // builder's own default
    }

    [Fact]
    public void ReadFrom_CodeOverrideAfter_WinsOverConfig()
    {
        var config = BuildConfig(("SinkSharp:MinimumLevel:Override:Microsoft", "Warning"));

        var builder = SinkSharpBuilder.Create()
            .ReadFrom(config)
            .MinimumLevelFor("Microsoft", LogLevel.Error); // explicit code call after ReadFrom wins

        builder.ResolveLevelForCategory("Microsoft.AspNetCore")
               .Should().Be(LogLevel.Error);
    }

    [Fact]
    public void ReadFrom_ConfigAfterCode_WinsOverEarlierCode()
    {
        var config = BuildConfig(("SinkSharp:MinimumLevel:Override:Microsoft", "Warning"));

        var builder = SinkSharpBuilder.Create()
            .MinimumLevelFor("Microsoft", LogLevel.Error) // set first
            .ReadFrom(config);                            // then overwritten by config, since it runs later

        builder.ResolveLevelForCategory("Microsoft.AspNetCore")
               .Should().Be(LogLevel.Warning, "whichever call runs last wins for the same category key");
    }

    [Fact]
    public void ReadFrom_InvalidDefaultLevelName_Throws()
    {
        var config = BuildConfig(("SinkSharp:MinimumLevel:Default", "Verbose")); // not a valid LogLevel name

        var act = () => SinkSharpBuilder.Create().ReadFrom(config);

        act.Should().Throw<InvalidOperationException>()
           .WithMessage("*SinkSharp:MinimumLevel:Default*")
           .WithMessage("*Verbose*");
    }

    [Fact]
    public void ReadFrom_InvalidOverrideLevelName_Throws()
    {
        var config = BuildConfig(("SinkSharp:MinimumLevel:Override:Microsoft", "NotALevel"));

        var act = () => SinkSharpBuilder.Create().ReadFrom(config);

        act.Should().Throw<InvalidOperationException>()
           .WithMessage("*Override:Microsoft*");
    }

    [Fact]
    public void ReadFrom_NullBuilder_ThrowsArgumentNullException()
    {
        SinkSharpBuilder builder = null!;
        var config = BuildConfig(("SinkSharp:MinimumLevel:Default", "Information"));

        var act = () => builder.ReadFrom(config);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ReadFrom_NullConfiguration_ThrowsArgumentNullException()
    {
        var builder = SinkSharpBuilder.Create();

        var act = () => builder.ReadFrom(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
