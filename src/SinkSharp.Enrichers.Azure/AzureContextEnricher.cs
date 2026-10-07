using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Enrichers.Azure;

/// <summary>
/// Enriches every log event with Azure resource context pulled from
/// environment variables set by App Service / Container Apps / AKS.
///
/// Adds: AzureRegion, AzureResourceGroup, AzureSubscriptionId,
///       AzureSiteName, AzureSlot, AzureInstanceId
///
/// Zero overhead when running outside Azure — values are cached at startup.
/// </summary>
/// <summary>Enriches log events with Azure context (region, resource group, slot, pod name) read once at startup.</summary>
public sealed class AzureContextEnricher : IEnricher
{
    private readonly IReadOnlyDictionary<string, string?> _azureProperties;

    /// <summary>Creates an enricher that reads Azure context from environment variables at startup.</summary>
    public AzureContextEnricher()
    {
        _azureProperties = new Dictionary<string, string?>
        {
            // App Service / Container Apps
            ["AzureSiteName"]        = Env("WEBSITE_SITE_NAME"),
            ["AzureSlot"]            = Env("WEBSITE_SLOT_NAME"),
            ["AzureRegion"]          = Env("REGION_NAME"),
            ["AzureResourceGroup"]   = Env("WEBSITE_RESOURCE_GROUP"),
            ["AzureSubscriptionId"]  = Env("WEBSITE_OWNER_NAME")?.Split('+').FirstOrDefault(),
            ["AzureInstanceId"]      = Env("WEBSITE_INSTANCE_ID")?[..8], // truncate

            // AKS / Container
            ["K8sNamespace"]         = Env("POD_NAMESPACE"),
            ["K8sPodName"]           = Env("POD_NAME"),
        }.Where(kv => kv.Value is not null)
         .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>Adds Region, ResourceGroup, Slot, and PodName properties if running in Azure.</summary>
    public void Enrich(LogEvent logEvent, IPropertyBag bag)
    {
        foreach (var (key, value) in _azureProperties)
            bag.AddOrUpdate(key, value);
    }

    private static string? Env(string name) =>
        System.Environment.GetEnvironmentVariable(name);
}

/// <summary>
/// Extension method for SinkSharpBuilder — builder.WithAzureContext()
/// </summary>
/// <summary>
/// Extension methods for registering <see cref="AzureContextEnricher"/> with <see cref="SinkSharp.Core.SinkSharpBuilder"/>.
/// </summary>
public static class AzureEnricherExtensions
{
    /// <summary>Adds <see cref="AzureContextEnricher"/> to stamp Azure region, resource group, slot, and pod name on every log event.</summary>
    /// <param name="builder">The <see cref="SinkSharp.Core.SinkSharpBuilder"/> to configure.</param>
    /// <returns>The same builder for chaining.</returns>
    public static SinkSharp.Core.SinkSharpBuilder WithAzureContext(
        this SinkSharp.Core.SinkSharpBuilder builder)
        => builder.WithEnricher(new AzureContextEnricher());
}
