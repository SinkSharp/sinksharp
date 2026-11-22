using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.Slack;

/// <summary>
/// SinkSharp sink that posts log events to a Slack channel via an "Incoming Webhook" —
/// no OAuth, no bot token, just a URL.
///
/// <para>
/// This is a <b>push</b> alerting channel, not a replacement for the Dashboard's <b>pull</b>
/// model: route only the events someone needs to see immediately. Give it its own per-sink
/// minimum level so routine Information/Warning traffic never reaches Slack:
/// </para>
/// <code>
/// builder.Services.AddSinkSharp(options => options
///     .WriteTo(new ColoredConsoleSink())
///     .WriteTo(new SlackWebhookSink(new SlackWebhookSinkOptions
///     {
///         WebhookUrl = builder.Configuration["Slack:WebhookUrl"]!,
///     }), LogLevel.Error));   // only Error and Critical reach Slack
/// </code>
///
/// <para>
/// Each message is Slack Block Kit: a header badge for the level, the rendered message,
/// a fields row (category, timestamp, correlation ID if present), and the exception as a
/// code block when one is attached.
/// </para>
/// </summary>
public sealed class SlackWebhookSink : ISink, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Default encoder escapes all non-ASCII (emoji, "…") as \uXXXX — valid JSON, but
        // makes the payload unreadable in logs/network captures while debugging. Slack and
        // Teams both decode either form identically, so this is purely for readability.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly SlackWebhookSinkOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    /// <inheritdoc/>
    public string Name => "Slack";

    /// <summary>Creates a <see cref="SlackWebhookSink"/> with the given <paramref name="options"/>.</summary>
    public SlackWebhookSink(SlackWebhookSinkOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.WebhookUrl))
            throw new ArgumentException("WebhookUrl is required.", nameof(options));

        if (options.HttpClient is { } supplied)
        {
            _http = supplied;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient { Timeout = options.Timeout };
            _ownsHttpClient = true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Throws if the webhook can't be reached after retries, so the pipeline's own
    /// sink-failure handling logs it and increments the failure counter — the same
    /// as any other sink, so every other sink keeps delivering events as normal.
    /// </remarks>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(BuildPayload(logEvent), JsonOptions);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _http.PostAsync(_options.WebhookUrl, content, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return;
            }
            catch (Exception) when (attempt < _options.MaxRetries)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300 * (attempt + 1)), ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default) => ValueTask.CompletedTask;

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_ownsHttpClient)
            _http.Dispose();
        return ValueTask.CompletedTask;
    }

    private object BuildPayload(LogEvent e)
    {
        var (emoji, label) = LevelBadge(e.Level);
        var message = Truncate(EffectiveMessage(e), _options.MaxFieldLength);

        var fields = new List<object>
        {
            new { type = "mrkdwn", text = $"*Category*\n{Truncate(e.Category, 200)}" },
            new { type = "mrkdwn", text = $"*Time (UTC)*\n{e.Timestamp:yyyy-MM-dd HH:mm:ss}" },
        };
        if (e.CorrelationId is { Length: > 0 } corr)
            fields.Add(new { type = "mrkdwn", text = $"*Correlation*\n{corr}" });

        var blocks = new List<object>
        {
            new
            {
                type = "header",
                text = new { type = "plain_text", text = $"{emoji} {label}", emoji = true },
            },
            new
            {
                type = "section",
                text = new { type = "mrkdwn", text = message },
            },
            new { type = "section", fields },
        };

        if (_options.IncludeException && e.Exception is { } ex)
        {
            blocks.Add(new
            {
                type = "section",
                text = new { type = "mrkdwn", text = $"```{Truncate(ex.ToString(), _options.MaxFieldLength)}```" },
            });
        }

        return new
        {
            text = $"{emoji} {label}: {Truncate(EffectiveMessage(e), 150)}", // notification fallback text
            username = _options.Username,
            icon_emoji = _options.IconEmoji,
            channel = _options.Channel,
            blocks,
        };
    }

    private static (string Emoji, string Label) LevelBadge(LogLevel level) => level switch
    {
        LogLevel.Critical => (":red_circle:", "CRITICAL"),
        LogLevel.Error => (":warning:", "ERROR"),
        LogLevel.Warning => (":large_yellow_circle:", "WARNING"),
        _ => (":information_source:", level.ToString().ToUpperInvariant()),
    };

    private static string Truncate(string? s, int max) =>
        string.IsNullOrEmpty(s) ? string.Empty : s.Length <= max ? s : s[..max] + "…";

    /// <summary>
    /// <see cref="LogEvent.RenderedMessage"/> is populated by the pipeline's formatter stage
    /// before sinks are invoked — it's empty on a <see cref="LogEvent"/> built any other way
    /// (a minimal custom pipeline that skips formatting, a direct <c>EmitAsync</c> call in a
    /// test). Falling back to the raw <see cref="LogEvent.MessageTemplate"/> means this sink
    /// never silently posts a blank message in that case.
    /// </summary>
    private static string EffectiveMessage(LogEvent e) =>
        string.IsNullOrEmpty(e.RenderedMessage) ? e.MessageTemplate : e.RenderedMessage;
}
