# SinkSharp.AlertingSample

Manual smoke test for `SinkSharp.Alerting` — demonstrates an `AlertRule`'s threshold/window/
cooldown behavior: fewer matching events than the threshold produces no alert, crossing the
threshold fires exactly one, and further matching events during the cooldown are suppressed.

## Run it

Zero setup required:

```bash
dotnet run
```

Alerts print to the console via a tiny inline delivery sink (`BannerAlertDeliverySink` at the
bottom of `Program.cs`) — this stands in for a real delivery sink so the demo needs no external
webhook.

### Seeing it deliver to Slack or Teams instead

Set one of the same environment variables `SinkSharp.WebhookAlertSample` uses, and this sample
wraps that sink with `AlertingSink` instead of printing a banner:

```bash
# PowerShell
$env:SLACK_WEBHOOK_URL = "https://hooks.slack.com/services/..."
# or
$env:TEAMS_WEBHOOK_URL = "https://outlook.office.com/webhook/..."
dotnet run
```

Running via Visual Studio (F5)? Fill the variable in under `Properties/launchSettings.json`
instead — Visual Studio doesn't inherit a shell's `$env:`/`export` assignments.

## What it does

Uses a short-fuse rule (`Threshold = 5`, `Window = 6s`, `Cooldown = 10s` — minutes in a real app,
seconds here so the demo finishes quickly) and walks through:

1. Four errors — below the threshold, no alert.
2. A fifth error — crosses the threshold, fires exactly one alert.
3. Five more errors immediately after — still inside the cooldown, so the rule stays quiet even
   though it keeps matching.
4. Waits out the 10-second cooldown, then repeats the burst — the rule fires again.

Expect exactly **two** alerts total (step 2 and step 4), not one per matching error — that one-
alert-per-spike behavior, instead of one per event, is the entire point of `SinkSharp.Alerting`.
