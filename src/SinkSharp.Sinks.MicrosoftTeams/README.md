# SinkSharp.Sinks.MicrosoftTeams

[![NuGet](https://img.shields.io/nuget/v/SinkSharp.Sinks.MicrosoftTeams.svg)](https://www.nuget.org/packages/SinkSharp.Sinks.MicrosoftTeams)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache_2.0-blue.svg)](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE)

Microsoft Teams alerting sink for [SinkSharp](https://www.nuget.org/packages/SinkSharp.Core) — high-performance structured logging for .NET 9.

Posts log events to a Teams channel as an **Adaptive Card**, via a channel webhook. Pair it with a per-sink minimum level so Teams only ever gets what someone needs to see right now, while the Dashboard and your other sinks keep getting everything.

## Install

```bash
dotnet add package SinkSharp.Core
dotnet add package SinkSharp.Sinks.MicrosoftTeams
```

## Get a webhook URL

Microsoft Teams channels now use **Workflows** for incoming webhooks — the current, actively supported path:

1. In the Teams channel: **⋯ → Workflows**.
2. Choose **"Post to a channel when a webhook request is received"**.
3. Name it, pick the destination channel, **Create flow**.
4. Copy the webhook URL it gives you (an `https://...logic.azure.com/...` or `...powerplatform.com/...` address). Treat it like a secret — anyone with it can post to that channel. Put it in configuration or a secret store, never in source.

This sink sends the Adaptive Card JSON shape that the Workflows webhook expects, so it works out of the box with today's setup.

## Usage

```csharp
builder.Services.AddSinkSharp(options => options
    .MinimumLevel(LogLevel.Information)
    .WriteTo(new ColoredConsoleSink())
    .WriteTo(new TeamsWebhookSink(new TeamsWebhookSinkOptions
    {
        WebhookUrl = builder.Configuration["Teams:WebhookUrl"]!,
    }), LogLevel.Error));   // ← only Error and Critical reach Teams
```

> **Always set a per-sink minimum level on this sink.** Without one it receives everything your pipeline's own `MinimumLevel` allows through — fine for a quiet background service, a flood for anything chatty. `LogLevel.Error` is the usual choice.

## What a card looks like

- A coloured level badge (🔴 CRITICAL, ⚠️ ERROR, …)
- The rendered message
- A fact set: category, UTC timestamp, correlation ID (if one is set on the event)
- The exception, as a monospace block, if one is attached

## Options

```csharp
new TeamsWebhookSinkOptions
{
    WebhookUrl       = "...",   // required — the Workflow webhook URL
    Timeout          = TimeSpan.FromSeconds(5),
    MaxRetries       = 1,       // extra attempts on a transient failure
    IncludeException = true,    // exception as a monospace block
    MaxFieldLength   = 2800,    // truncates long messages/exceptions
    HttpClient       = null,    // bring your own (e.g. IHttpClientFactory); Timeout is then ignored
}
```

## Resilience

- A failed POST retries once by default (300ms, then 600ms back-off) before giving up.
- Beyond that, `EmitAsync` hands off to SinkSharp's pipeline, which handles it the same way it handles any sink: logged to stderr and counted, with **every other sink continuing to deliver events as normal**. Your logging keeps running smoothly no matter what Teams is doing.
- The HTTP timeout defaults to 5 seconds. Keep it short: this sink is normally used for Error/Critical only, so volume is low, but a hung call still occupies a slot in that event's sink fan-out until it completes or times out.

## Relationship to the Dashboard

This is a **push** channel for the handful of events someone needs to see immediately. The [Dashboard](https://www.nuget.org/packages/SinkSharp.Sinks.Dashboard) stays the **pull** model for browsing everything — Teams doesn't replace it, it alerts on top of it.

## Dependencies

- `SinkSharp.Core`
- No external HTTP library — uses `System.Net.Http.HttpClient` and `System.Text.Json`, both in the BCL.

## Release notes

### v1.0.0
- Initial release — `TeamsWebhookSink`, posts an Adaptive Card to a Teams channel Workflow webhook, today's supported way to post into a channel
- Card: level badge, rendered message, a fact set (category/timestamp/correlation-id), and the exception as a monospace block
- One retry with short back-off on a transient failure (configurable via `MaxRetries`); a persistent failure throws so the pipeline's own sink-failure handling logs and counts it, same as any other sink
- Short default HTTP timeout (5s) so a hung webhook call doesn't stall the event's sink fan-out; bring your own `HttpClient` (e.g. from `IHttpClientFactory`) via `TeamsWebhookSinkOptions.HttpClient`
- Falls back to the raw message template if `RenderedMessage` hasn't been populated yet (only relevant if the sink is driven outside the standard pipeline), so every card posted to Teams is always meaningful

## Links

| | |
|---|---|
| 🌐 Website | [https://www.sinksharp.com](https://www.sinksharp.com) |
| 📦 NuGet | [nuget.org/profiles/sinksharp](https://www.nuget.org/profiles/sinksharp) |
| 🧪 Samples | [SinkSharp-Logging-Samples](https://github.com/SinkSharp/SinkSharp-Logging-Samples) |
| 📋 Changelog | [CHANGELOG.md](https://github.com/SinkSharp/.github/blob/main/profile/CHANGELOG.md) |
| 📧 Support | [support@sinksharp.com](mailto:support@sinksharp.com) |
| 📄 Licence | [Apache 2.0](https://github.com/SinkSharp/.github/blob/main/profile/LICENSE) |
