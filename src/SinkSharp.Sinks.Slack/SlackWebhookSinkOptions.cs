namespace SinkSharp.Sinks.Slack;

/// <summary>
/// Configuration for <see cref="SlackWebhookSink"/>.
/// </summary>
public sealed class SlackWebhookSinkOptions
{
    /// <summary>
    /// The Slack "Incoming Webhook" URL (Slack App settings → Incoming Webhooks → Add New Webhook
    /// to Workspace). Required. Treat this like a secret — anyone with the URL can post to the
    /// channel it's bound to.
    /// </summary>
    public required string WebhookUrl { get; init; }

    /// <summary>
    /// Overrides the channel the webhook was created for, e.g. <c>"#incidents"</c>. Most workspaces
    /// disable this override by default (Slack posts to the webhook's configured channel regardless).
    /// <c>null</c> (default) leaves it unset.
    /// </summary>
    public string? Channel { get; init; }

    /// <summary>Display name for the posting bot. Default <c>"SinkSharp"</c>.</summary>
    public string? Username { get; init; } = "SinkSharp";

    /// <summary>Slack emoji shorthand for the bot's avatar. Default <c>":rotating_light:"</c>.</summary>
    public string? IconEmoji { get; init; } = ":rotating_light:";

    /// <summary>
    /// Per-request HTTP timeout. Kept short by design — this sink normally only carries
    /// Error/Critical events (via <c>WriteTo(sink, LogLevel.Error)</c>), but a hung webhook
    /// call still occupies a slot in the pipeline's per-event <c>Task.WhenAll</c> fan-out
    /// until it completes or times out. Default 5 seconds. Ignored if <see cref="HttpClient"/>
    /// is supplied — set the timeout on that client instead.
    /// </summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Extra attempts after the first failed POST, with a short back-off between them
    /// (300ms, 600ms, …). Default <c>1</c> — one retry absorbs a single transient blip
    /// without turning a brief Slack hiccup into a storm of pipeline failure logs.
    /// Set to <c>0</c> to disable retries.
    /// </summary>
    public int MaxRetries { get; init; } = 1;

    /// <summary>
    /// Whether to include the exception's <c>ToString()</c> (type, message, stack trace) as a
    /// code block in the message. Default <c>true</c>. Turn off if stack traces are considered
    /// too sensitive for the destination channel.
    /// </summary>
    public bool IncludeException { get; init; } = true;

    /// <summary>
    /// Maximum characters kept from the rendered message and the exception text before
    /// truncating with "…". Keeps a single huge event from producing a Slack API error
    /// (Block Kit text fields cap at 3000 characters) or an unreadable wall of text.
    /// Default <c>2800</c>.
    /// </summary>
    public int MaxFieldLength { get; init; } = 2800;

    /// <summary>
    /// Reuse an existing <see cref="System.Net.Http.HttpClient"/> (e.g. one from
    /// <c>IHttpClientFactory</c>) instead of letting the sink create and own its own.
    /// When supplied, the sink never disposes it and <see cref="Timeout"/> is ignored —
    /// configure the timeout on the supplied client itself.
    /// </summary>
    public HttpClient? HttpClient { get; init; }
}
