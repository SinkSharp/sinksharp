// Manual smoke test — pushes real events to a real Log Analytics workspace via a Data
// Collection Rule, exercising SinkSharp.Sinks.AzureMonitor end to end. Not part of the test
// suite (AzureMonitorSinkTests.cs already covers the sink's logic against a mocked
// LogsIngestionClient — no Azure resources needed for that). This sample is for confirming
// your own DCE/DCR/table setup actually works; see README.md in this folder for the
// one-time Azure setup this needs before running.
using Azure.Identity;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.Console;
using SinkSharp.Sinks.AzureMonitor;

var endpointStr = Environment.GetEnvironmentVariable("AZURE_DCE_ENDPOINT");
var ruleId       = Environment.GetEnvironmentVariable("AZURE_DCR_IMMUTABLE_ID");
var streamNameEnv = Environment.GetEnvironmentVariable("AZURE_STREAM_NAME");
// IsNullOrEmpty, not ?? — a launchSettings.json template that leaves this key present but
// blank (common when scaffolded) sets it to "", not null, and "" would otherwise sail past
// the ?? fallback straight into the SDK, which rejects an empty stream name.
var streamName = string.IsNullOrEmpty(streamNameEnv) ? "Custom-SinkSharpLogs_CL" : streamNameEnv;

// Print what this process actually sees — the #1 cause of "nothing arrived" is a mismatch
// between where you set the variable and where you ran this from (a PowerShell $env:
// assignment doesn't carry into a separate Visual Studio debug run; Visual Studio reads
// Properties/launchSettings.json instead).
Console.WriteLine($"AZURE_DCE_ENDPOINT:      {endpointStr ?? "(not set)"}");
Console.WriteLine($"AZURE_DCR_IMMUTABLE_ID:  {Mask(ruleId)}");
Console.WriteLine($"AZURE_STREAM_NAME:       {streamName}");

if (endpointStr is null || ruleId is null)
{
    Console.WriteLine();
    Console.WriteLine("AZURE_DCE_ENDPOINT and AZURE_DCR_IMMUTABLE_ID are both required — set them and run again.");
    Console.WriteLine("Running via `dotnet run`: set them in the same terminal, right before the command.");
    Console.WriteLine("Running via Visual Studio (F5): fill them in under Properties/launchSettings.json instead.");
    Console.WriteLine();
    Console.WriteLine("Don't have a DCE/DCR yet? See README.md in this folder for the one-time Azure setup.");
    return;
}

static string Mask(string? id) =>
    id is null ? "(not set)" : id.Length > 12 ? $"{id[..12]}... ({id.Length} chars)" : id;

var azureSink = new AzureMonitorSink(new AzureMonitorSinkOptions
{
    Endpoint             = new Uri(endpointStr),
    DataCollectionRuleId = ruleId,
    StreamName           = streamName,
    // DefaultAzureCredential — picks up your `az login` session locally, managed
    // identity once deployed to Azure. Override only if you need a specific credential
    // (ClientSecretCredential, ManagedIdentityCredential with a user-assigned identity's
    // client ID, etc.) — see the package README's "Bring your own LogsIngestionClient"
    // section for that.
    Credential     = new DefaultAzureCredential(),
    BatchSize      = 10,                        // small on purpose, so this sample flushes promptly
    FlushInterval  = TimeSpan.FromSeconds(3),
    UploadTimeout  = TimeSpan.FromSeconds(15),
    OnUploadError  = args =>
        Console.WriteLine($"  [partial upload failure] {args.FailedLogs.Count()} record(s) rejected: {args.Exception.Message}"),
});

// Verifies the whole chain — credential, DCE reachability, DCR ID, stream name — before relying
// on it below. Writes one real, clearly-tagged row (Category = "SinkSharp.ConnectivityTest") to
// your table; see the package README's "Verifying connectivity at startup" section.
Console.WriteLine();
Console.WriteLine("Testing Azure Monitor connectivity (writes one tagged test row to your table)...");
var connectionOk = await azureSink.TestConnectionAsync();
Console.WriteLine(connectionOk
    ? "  Connected — DCE, DCR, stream, and credential all check out."
    : "  FAILED — check AZURE_DCE_ENDPOINT/AZURE_DCR_IMMUTABLE_ID/AZURE_STREAM_NAME, and that your identity has the 'Monitoring Metrics Publisher' role on the DCR.");

var builder = SinkSharpBuilder.Create()
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(azureSink);

var logger = builder.BuildLogger("AzureMonitorSample");

logger.Log(LogLevel.Information, "Order {OrderId} created for {Customer}", 1001, "alice");
logger.Log(LogLevel.Warning, "Inventory low for {Sku} — {Remaining} left", "SKU-42", 3);

try
{
    throw new InvalidOperationException("Simulated failure for the Azure Monitor smoke test");
}
catch (Exception ex)
{
    logger.Log(LogLevel.Error, ex, "Order {OrderId} failed to process", 1001);
}

logger.Log(LogLevel.Critical, "Payment gateway unreachable — all checkouts are failing");

// Wait for every enqueued event to actually finish processing — including the ingestion
// HTTP call itself — rather than guessing with a fixed delay. See WebhookAlertSample's
// Program.cs for why a plain Task.Delay isn't safe here (DNS, TLS handshake, token
// acquisition on first call can all take longer than a short fixed wait).
Console.WriteLine();
Console.WriteLine("Flushing — waiting for the Azure Monitor upload(s) to complete...");
await builder.GetQueue().DrainAndStopAsync();
Console.WriteLine("Done — query your table in Log Analytics to confirm, e.g.:");
Console.WriteLine($"  SinkSharpLogs_CL | where TimeGenerated > ago(5m) | order by TimeGenerated desc");
Console.WriteLine("(allow a minute or two for ingestion — Log Analytics isn't instant.)");
