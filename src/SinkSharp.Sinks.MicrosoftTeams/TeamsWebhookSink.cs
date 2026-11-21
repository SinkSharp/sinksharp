using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.MicrosoftTeams;

/// <summary>
/// SinkSharp sink that posts log events to a Microsoft Teams channel via a channel webhook,
/// as an Adaptive Card.
///
/// <para>
/// Teams channels use a <b>Workflow</b> webhook today
/// ("Post to a channel when a webhook request is received"), and this sink sends the
/// Adaptive Card payload shape that workflow expects, so it works out of the box.
/// </para>
///
/// <para>
/// This is a <b>push</b> alerting channel, not a replacement for the Dashboard's <b>pull</b>
/// model: route only the events someone needs to see immediately, with a per-sink minimum
/// level:
/// </para>
/// <code>
/// builder.Services.AddSinkSharp(options => options
///     .WriteTo(new ColoredConsoleSink())
///     .WriteTo(new TeamsWebhookSink(new TeamsWebhookSinkOptions
///     {
///         WebhookUrl = builder.Configuration["Teams:WebhookUrl"]!,
///     }), LogLevel.Error));   // only Error and Critical reach Teams
/// </code>
/// </summary>
public sealed class TeamsWebhookSink : ISink, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Default encoder escapes all non-ASCII (emoji, "…") as \uXXXX — valid JSON, but
        // makes the payload unreadable in logs/network captures while debugging. Teams
        // decodes either form identically, so this is purely for readability.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly TeamsWebhookSinkOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    /// <inheritdoc/>
    public string Name => "Teams";

    /// <summary>Creates a <see cref="TeamsWebhookSink"/> with the given <paramref name="options"/>.</summary>
    public TeamsWebhookSink(TeamsWebhookSinkOptions options)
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
        var (color, label) = LevelBadge(e.Level);
        var message = Truncate(EffectiveMessage(e), _options.MaxFieldLength);

        var facts = new List<object>
        {
            new { title = "Category", value = Truncate(e.Category, 200) },
            new { title = "Time (UTC)", value = e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss") },
        };
        if (e.CorrelationId is { Length: > 0 } corr)
            facts.Add(new { title = "Correlation", value = corr });

        var body = new List<object>
        {
            new { type = "TextBlock", size = "Large", weight = "Bolder", text = label, color },
            new { type = "TextBlock", text = message, wrap = true },
            new { type = "FactSet", facts },
        };

        if (_options.IncludeException && e.Exception is { } ex)
        {
            body.Add(new
            {
                type = "TextBlock",
                text = Truncate(ex.ToString(), _options.MaxFieldLength),
                wrap = true,
                fontType = "Monospace",
                size = "Small",
            });
        }

        var card = new
        {
            type = "AdaptiveCard",
            version = "1.4",
            body,
        };

        return new
        {
            type = "message",
            attachments = new object[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    content = card,
                },
            },
        };
    }

    private static (string Color, string Label) LevelBadge(LogLevel level) => level switch
    {
        LogLevel.Critical => ("attention", "🔴 CRITICAL"),
        LogLevel.Error => ("attention", "⚠️ ERROR"),
        LogLevel.Warning => ("warning", "⚠️ WARNING"),
        _ => ("accent", level.ToString().ToUpperInvariant()),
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
