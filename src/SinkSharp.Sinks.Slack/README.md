# SinkSharp.Sinks.Slack

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.Slack.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.Slack)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Slack alerting sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9.

Posts log events to a Slack channel through an **Incoming Webhook** — no OAuth app, no bot token, just a URL. Pair it with a per-sink minimum level so Slack only ever gets what someone needs to see right now, while the Dashboard and your other sinks keep getting everything.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.Slack
```

## Get a webhook URL

1. In Slack: **Apps → Incoming Webhooks** (or create a Slack app and enable Incoming Webhooks under **Features**).
2. **Add New Webhook to Workspace**, pick the destination channel, **Allow**.
3. Copy the `https://hooks.slack.com/services/...` URL. Treat it like a secret — anyone with it can post to that channel. Put it in configuration or a secret store, never in source.

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new SlackWebhookSink(new SlackWebhookSinkOptions
    {
        WebhookUrl = builder.Configuration["Slack:WebhookUrl"]!,
    }), LogLevel.Error));   // ← only Error and Critical reach Slack
```

> **Always set a per-sink minimum level on this sink.** Without one it receives everything your pipeline's own `MinimumLevel` allows through — fine for a quiet background service, a flood for anything chatty. `LogLevel.Error` is the usual choice.

## What a message looks like

- A header badge for the level (🔴 CRITICAL, ⚠️ ERROR, …)
- The rendered message
- A fields row: category, UTC timestamp, correlation ID (if one is set on the event)
- The exception, as a code block, if one is attached

## Options

```csharp
new SlackWebhookSinkOptions
{
    WebhookUrl       = "...",             // required
    Channel          = null,              // override the webhook's channel — most workspaces ignore this
    Username         = "SinkSharp",        // bot display name
    IconEmoji        = ":rotating_light:", // bot avatar
    Timeout          = TimeSpan.FromSeconds(5),
    MaxRetries       = 1,                 // extra attempts on a transient failure
    IncludeException = true,              // exception as a code block
    MaxFieldLength   = 2800,              // truncates long messages/exceptions
    HttpClient       = null,              // bring your own (e.g. IHttpClientFactory); Timeout is then ignored
}
```

## Resilience

- A failed POST retries once by default (300ms, then 600ms back-off) before giving up.
- Beyond that, `EmitAsync` hands off to SinkSharp's pipeline, which handles it the same way it handles any sink: logged to stderr and counted, with **every other sink continuing to deliver events as normal**. Your logging keeps running smoothly no matter what Slack is doing.
- The HTTP timeout defaults to 5 seconds. Keep it short: this sink is normally used for Error/Critical only, so volume is low, but a hung call still occupies a slot in that event's sink fan-out until it completes or times out.

## Why a webhook

Incoming Webhooks give you the simplest possible path to a channel: no app installation flow, no OAuth scopes, no token to rotate — just a URL from your workspace admin. That's exactly the right amount of ceremony for "post an alert to a channel." For richer interaction (buttons, slash commands, reading messages back), the Slack Bot API is the tool for that job.

## Relationship to the Dashboard

This is a **push** channel for the handful of events someone needs to see immediately. The [Dashboard](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard) stays the **pull** model for browsing everything — Slack doesn't replace it, it alerts on top of it.

## Dependencies

- `SinkSharp.Core`
- No external HTTP library — uses `System.Net.Http.HttpClient` and `System.Text.Json`, both in the BCL.

## Release notes

### v1.0.0
- Initial release — `SlackWebhookSink`, posts to a Slack Incoming Webhook URL, no OAuth or bot token needed
- Block Kit formatting: level badge, message, category/timestamp/correlation-id fields, exception as a code block
- One retry with short back-off on a transient failure (configurable via `MaxRetries`); a persistent failure throws so the pipeline's own sink-failure handling logs and counts it, same as any other sink
- Short default HTTP timeout (5s) so a hung webhook call doesn't stall the event's sink fan-out; bring your own `HttpClient` (e.g. from `IHttpClientFactory`) via `SlackWebhookSinkOptions.HttpClient`
- Falls back to the raw message template if `RenderedMessage` hasn't been populated yet (only relevant if the sink is driven outside the standard pipeline), so every message posted to Slack is always meaningful

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
