// Manual smoke test — demonstrates SinkSharp.Alerting's threshold/window/cooldown behavior.
// Not part of the test suite; run directly with `dotnet run`. Works with zero setup (alerts
// print to the console via a tiny inline delivery sink below), or set SLACK_WEBHOOK_URL /
// TEAMS_WEBHOOK_URL (same variables as SinkSharp.WebhookAlertSample) to see the real Slack/
// Teams delivery path instead — AlertingSink wraps whatever ISink you give it.
using Microsoft.Extensions.Logging;
using SinkSharp.Alerting;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Sinks.Console;
using SinkSharp.Sinks.MicrosoftTeams;
using SinkSharp.Sinks.Slack;

var slackUrl = Environment.GetEnvironmentVariable("SLACK_WEBHOOK_URL");
var teamsUrl = Environment.GetEnvironmentVariable("TEAMS_WEBHOOK_URL");

Console.WriteLine($"SLACK_WEBHOOK_URL: {Mask(slackUrl)}");
Console.WriteLine($"TEAMS_WEBHOOK_URL: {Mask(teamsUrl)}");
Console.WriteLine();

static string Mask(string? url) =>
    url is null ? "(not set — alerts print to this console instead)"
                : url.Length > 20 ? $"{url[..20]}... ({url.Length} chars)" : "(set, but looks too short)";

// Pick a delivery sink: a real webhook if you've set one, otherwise this sample's own tiny
// console sink (defined at the bottom of this file) so the demo runs with zero setup.
ISink delivery = teamsUrl is not null
    ? new TeamsWebhookSink(new TeamsWebhookSinkOptions { WebhookUrl = teamsUrl })
    : slackUrl is not null
        ? new SlackWebhookSink(new SlackWebhookSinkOptions { WebhookUrl = slackUrl })
        : new BannerAlertDeliverySink();

// Deliberately short Window/Cooldown so this sample finishes in a few seconds — in a real
// app these would be minutes (see the package README's example: Threshold=10, Window=5m,
// Cooldown=15m for an "error spike" rule).
var builder = SinkSharpBuilder.Create()
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new AlertingSink(delivery,
    [
        new AlertRule
        {
            Name      = "error-spike",
            Predicate = e => e.Level >= LogLevel.Error,
            Threshold = 5,
            Window    = TimeSpan.FromSeconds(6),
            Cooldown  = TimeSpan.FromSeconds(10),
        },
    ]));

var logger = builder.BuildLogger("AlertingSample");

Console.WriteLine("1) Four errors — below the threshold of 5, so no alert fires yet.");
for (var i = 0; i < 4; i++)
    logger.Log(LogLevel.Error, "Simulated error #{Number}", i + 1);
await Task.Delay(300);

Console.WriteLine("2) A fifth error — crosses the threshold, fires exactly one alert.");
logger.Log(LogLevel.Error, "Simulated error #5 — this one tips the rule over");
await Task.Delay(300);

Console.WriteLine("3) Five more errors immediately after — still inside the 10s cooldown,");
Console.WriteLine("   so the rule stays quiet even though it keeps matching.");
for (var i = 0; i < 5; i++)
    logger.Log(LogLevel.Error, "Simulated error #{Number} (during cooldown)", i + 6);
await Task.Delay(300);

Console.WriteLine("4) Waiting out the cooldown (10s), then repeating the burst — the rule");
Console.WriteLine("   can fire again once its cooldown has elapsed.");
await Task.Delay(TimeSpan.FromSeconds(10));
for (var i = 0; i < 5; i++)
    logger.Log(LogLevel.Error, "Simulated error #{Number} (after cooldown)", i + 11);

Console.WriteLine();
Console.WriteLine("Flushing — waiting for delivery to complete...");
await builder.GetQueue().DrainAndStopAsync();
Console.WriteLine("Done — expect exactly two alerts above (step 2 and step 4), not one per error.");

// A minimal ISink that just prints distinctly when AlertingSink hands it a fired alert —
// stands in for a real delivery sink (Slack/Teams/PagerDuty/etc.) so this sample needs no
// external webhook to demonstrate the threshold/window/cooldown behavior.
sealed class BannerAlertDeliverySink : ISink
{
    public string Name => "ConsoleBanner";

    public ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var original = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.WriteLine();
        Console.WriteLine("🚨🚨🚨  ALERT FIRED  🚨🚨🚨");
        Console.WriteLine(logEvent.MessageTemplate);
        Console.WriteLine();
        Console.ForegroundColor = original;
        return ValueTask.CompletedTask;
    }

    public ValueTask FlushAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
}
