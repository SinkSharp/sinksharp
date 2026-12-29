# SinkSharp.Alerting

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Alerting.svg)](https://www.nuget.org/packages/SinkSharp.Alerting)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Threshold-based alert rules for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9.

A per-sink minimum level (`WriteTo(teamsSink, LogLevel.Error)`) already answers "notify me about every error." `SinkSharp.Alerting` answers a different question: **"notify me once when errors start spiking"** — N matching events within a trailing window, then one alert, then a cooldown before it can fire again. It delivers through any sink you already have wired up — [Microsoft Teams](https://www.nuget.org/packages/SinkSharp.Sinks.MicrosoftTeams) and [Slack](https://www.nuget.org/packages/SinkSharp.Sinks.Slack) are the obvious choices, but any `ISink` works.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Alerting
dotnet add package SinkSharp.Sinks.MicrosoftTeams   # or SinkSharp.Sinks.Slack, or both
```

## Usage

```csharp
var teams = new TeamsWebhookSink(new TeamsWebhookSinkOptions
{
    WebhookUrl = builder.Configuration["Teams:WebhookUrl"]!,
});

builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new AlertingSink(teams,
    [
        new AlertRule
        {
            Name      = "error-spike",
            Predicate = e => e.Level >= LogLevel.Error,
            Threshold = 10,
            Window    = TimeSpan.FromMinutes(5),
            Cooldown  = TimeSpan.FromMinutes(15),
        },
    ])));
```

With this wired in: fewer than 10 errors in any 5-minute window and Teams hears nothing; the 10th one fires a single alert — delivered as an Adaptive Card in the channel — and the rule then stays quiet for 15 minutes even if more errors keep arriving, so one incident produces one notification instead of a flood.

### Delivering to Slack instead

Same pattern — swap the delivery sink for `SlackWebhookSink`, everything else about `AlertingSink`/`AlertRule` is unchanged:

```csharp
var slack = new SlackWebhookSink(new SlackWebhookSinkOptions
{
    WebhookUrl = builder.Configuration["Slack:WebhookUrl"]!,
});

builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new AlertingSink(slack,
    [
        new AlertRule
        {
            Name      = "error-spike",
            Predicate = e => e.Level >= LogLevel.Error,
            Threshold = 10,
            Window    = TimeSpan.FromMinutes(5),
            Cooldown  = TimeSpan.FromMinutes(15),
        },
    ])));
```

The fired alert renders via Slack's Block Kit formatting, same fields as the Teams card (level badge, matched count/window, triggering message, exception block if present).

**Want it in both Teams and Slack?** Use two separate `AlertingSink` instances — one wrapping `teams`, one wrapping `slack` — each with its own `WriteTo(...)` call, rather than trying to make one `AlertingSink` deliver to two places. That also keeps each channel's cooldown/window independent, which matters if, say, Teams is your team's primary channel and Slack is just an on-call escalation.

## Rules

```csharp
new AlertRule
{
    Name      = "db-timeouts",                               // required — shown in the alert message
    Predicate = e => e.Category == "Data" && e.Level >= LogLevel.Error,  // defaults to Error/Critical
    Threshold = 5,                                            // matching events that fire the alert
    Window    = TimeSpan.FromMinutes(5),                      // trailing window the count is measured over
    Cooldown  = TimeSpan.FromMinutes(15),                     // quiet period after firing
}
```

An `AlertingSink` takes one or more rules and evaluates all of them against every event it receives, independently — each rule keeps its own window and cooldown. A cheap `Predicate` matters: it runs on the hot path for every event the sink sees, so give the sink its own minimum level (the two-argument `WriteTo` overload) when a rule only ever cares above some severity, to skip the predicate check entirely on events you already know can't match.

## What gets delivered

When a rule fires, `AlertingSink` builds one event summarizing the rule name, how many events matched, the actual elapsed span, the configured threshold/window, and the triggering event's own message — then hands it to the delivery sink exactly as if it were a normal log event. A Teams or Slack delivery sink renders it with its usual level badge, fact set, and (if the triggering event had one) exception block.

## Relationship to a per-sink minimum level

These compose, they don't replace each other:

- `WriteTo(teamsSink, LogLevel.Error)` — every error reaches Teams, individually. Good for low-volume services where each error is worth a look.
- `WriteTo(new AlertingSink(teamsSink, rules))` — only a *spike* reaches Teams, as one summary. Good for anything where individual errors are routine and what matters is the rate changing.

Most setups use one or the other per channel, not both on the same delivery sink — sending a service's errors to Teams both individually and as spike alerts means every spike shows up twice.

## Resilience

- A rule's sliding-window count is in-process, lock-protected, and O(1) amortized per event — no external state store, no extra network calls beyond the delivery sink's own.
- Delivery failures are not swallowed here: they surface through the pipeline's own sink-failure logging (stderr + `LogPipeline.SinkFailureCount`), the same as any other sink's failures — including a broken Teams/Slack webhook.
- `AlertingSink.SupportsSafeShutdownRetry` forwards the delivery sink's own value, so the pipeline's shutdown-retry behavior for the wrapped sink is unaffected by wrapping it in alerting.

## Dependencies

- `SinkSharp.Core`
- No external HTTP library of its own — delivery goes through whatever sink you give it.

## Release notes

### v1.0.0
- Initial release — `AlertRule` (predicate, threshold, window, cooldown) and `AlertingSink` (wraps any `ISink` as the delivery transport)
- Per-rule sliding-window counting with a built-in cooldown, so a sustained spike produces one alert rather than one per event
- Delivered via the wrapped sink's own `EmitAsync`/formatting — a Teams or Slack delivery sink renders the alert with its usual level badge and fact set
- Forwards `ISink.SupportsSafeShutdownRetry` from the delivery sink; delivery failures surface through the pipeline's own sink-failure logging, same as every other sink

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
