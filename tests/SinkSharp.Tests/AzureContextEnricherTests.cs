using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Enrichers.Azure;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for AzureContextEnricher — reads Azure env vars once at startup.
/// Uses environment variable injection via test setup/teardown.
/// </summary>
public sealed class AzureContextEnricherTests : IDisposable
{
    // Track vars we set so we can clean them up
    private readonly List<string> _setVars = [];

    private void SetEnv(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        _setVars.Add(name);
    }

    public void Dispose()
    {
        foreach (var v in _setVars)
            Environment.SetEnvironmentVariable(v, null);
    }

    // ── App Service properties ─────────────────────────────────────────────────

    [Fact]
    public void Enrich_AppService_SiteNameStamped()
    {
        SetEnv("WEBSITE_SITE_NAME", "my-order-api");
        var (ev, _) = EnrichEvent();
        ev.Properties.Should().ContainKey("AzureSiteName");
        ev.Properties["AzureSiteName"].Should().Be("my-order-api");
    }

    [Fact]
    public void Enrich_AppService_SlotStamped()
    {
        SetEnv("WEBSITE_SLOT_NAME", "staging");
        var (ev, _) = EnrichEvent();
        ev.Properties["AzureSlot"].Should().Be("staging");
    }

    [Fact]
    public void Enrich_AppService_RegionStamped()
    {
        SetEnv("REGION_NAME", "East US");
        var (ev, _) = EnrichEvent();
        ev.Properties["AzureRegion"].Should().Be("East US");
    }

    [Fact]
    public void Enrich_AppService_ResourceGroupStamped()
    {
        SetEnv("WEBSITE_RESOURCE_GROUP", "rg-production");
        var (ev, _) = EnrichEvent();
        ev.Properties["AzureResourceGroup"].Should().Be("rg-production");
    }

    // ── AKS / Container Apps ───────────────────────────────────────────────────

    [Fact]
    public void Enrich_AKS_PodNameStamped()
    {
        SetEnv("POD_NAME", "order-api-6d4b9c-xk8p2");
        var (ev, _) = EnrichEvent();
        ev.Properties["K8sPodName"].Should().Be("order-api-6d4b9c-xk8p2");
    }

    [Fact]
    public void Enrich_AKS_NamespaceStamped()
    {
        SetEnv("POD_NAMESPACE", "production");
        var (ev, _) = EnrichEvent();
        ev.Properties["K8sNamespace"].Should().Be("production");
    }

    // ── Missing vars — safe locally ────────────────────────────────────────────

    [Fact]
    public void Enrich_NoAzureVars_NoPropertiesAdded()
    {
        // Ensure vars are not set
        var azureVars = new[]
        {
            "WEBSITE_SITE_NAME", "WEBSITE_SLOT_NAME", "REGION_NAME",
            "WEBSITE_RESOURCE_GROUP", "WEBSITE_OWNER_NAME", "WEBSITE_INSTANCE_ID",
            "POD_NAME", "POD_NAMESPACE"
        };
        foreach (var v in azureVars)
            Environment.SetEnvironmentVariable(v, null);

        var (ev, _) = EnrichEvent();

        var azureKeys = new[]
        {
            "AzureSiteName", "AzureSlot", "AzureRegion", "AzureResourceGroup",
            "AzureSubscriptionId", "AzureInstanceId", "K8sPodName", "K8sNamespace"
        };
        foreach (var key in azureKeys)
            ev.Properties.Should().NotContainKey(key,
                "missing Azure env vars should not produce null properties");
    }

    [Fact]
    public void Enrich_PartialAzureVars_OnlyPresentVarsAdded()
    {
        // Only set some
        SetEnv("WEBSITE_SITE_NAME", "my-app");
        SetEnv("POD_NAME", "pod-abc");
        // Leave others unset

        var (ev, _) = EnrichEvent();

        ev.Properties.Should().ContainKey("AzureSiteName");
        ev.Properties.Should().ContainKey("K8sPodName");
        ev.Properties.Should().NotContainKey("AzureSlot");
        ev.Properties.Should().NotContainKey("K8sNamespace");
    }

    // ── Read-once at startup ───────────────────────────────────────────────────

    [Fact]
    public void Enrich_ValuesReadOnceAtConstruction_NotOnEachCall()
    {
        SetEnv("WEBSITE_SITE_NAME", "original-name");
        var enricher = new AzureContextEnricher(); // reads at construction

        // Change env var AFTER construction — should NOT be reflected
        Environment.SetEnvironmentVariable("WEBSITE_SITE_NAME", "changed-name");
        _setVars.Add("WEBSITE_SITE_NAME");

        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag = new TestPropertyBag(ev);
        enricher.Enrich(ev, bag);

        ev.Properties["AzureSiteName"].Should().Be("original-name",
            "Azure context is read once at startup — runtime changes are not picked up");
    }

    // ── Multiple events ────────────────────────────────────────────────────────

    [Fact]
    public void Enrich_MultipleEvents_SameValuesStamped()
    {
        SetEnv("REGION_NAME", "West Europe");
        var enricher = new AzureContextEnricher();

        var ev1  = new LogEvent(LogLevel.Information, "msg1", [], null, null);
        var ev2  = new LogEvent(LogLevel.Information, "msg2", [], null, null);
        enricher.Enrich(ev1, new TestPropertyBag(ev1));
        enricher.Enrich(ev2, new TestPropertyBag(ev2));

        ev1.Properties["AzureRegion"].Should().Be("West Europe");
        ev2.Properties["AzureRegion"].Should().Be("West Europe");
    }

    // ── Extension method ───────────────────────────────────────────────────────

    [Fact]
    public async Task WithAzureContext_RegistersEnricher()
    {
        SetEnv("WEBSITE_SITE_NAME", "test-site");

        var captured = new List<LogEvent>();
        var builder = SinkSharp.Core.SinkSharpBuilder.Create()
            .WithAzureContext()
            .WriteTo(new SnapshotSink(captured));

        builder.BuildLogger("Test")
            .Log(LogLevel.Information, "test");

        await Task.Delay(200, TestContext.Current.CancellationToken);

        captured.Should().NotBeEmpty();
        captured[0].Properties.Should().ContainKey("AzureSiteName");

        await builder.GetQueue().DisposeAsync();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static (LogEvent ev, AzureContextEnricher enricher) EnrichEvent()
    {
        var enricher = new AzureContextEnricher();
        var ev       = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag      = new TestPropertyBag(ev);
        enricher.Enrich(ev, bag);
        return (ev, enricher);
    }

    private sealed class SnapshotSink(List<LogEvent> captured) : SinkSharp.Core.Abstractions.ISink
    {
        public string Name => "Snapshot";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            var snap = new LogEvent(e.Level, e.MessageTemplate, [], e.Exception, e.Category);
            foreach (var kv in e.Properties) snap.Properties[kv.Key] = kv.Value;
            captured.Add(snap);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
