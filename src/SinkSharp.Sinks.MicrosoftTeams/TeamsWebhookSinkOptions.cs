namespace SinkSharp.Sinks.MicrosoftTeams;

/// <summary>
/// Configuration for <see cref="TeamsWebhookSink"/>.
/// </summary>
public sealed class TeamsWebhookSinkOptions
{
    /// <summary>
    /// The Teams channel's webhook URL. Create this from the channel's <b>Workflows</b> app:
    /// <c>⋯ on the channel → Workflows → "Post to a channel when a webhook request is
    /// received"</c>. That flow gives you an <c>https://...logic.azure.com/...</c> (or
    /// <c>...powerplatform.com/...</c>) URL, which is what this sink expects — it sends the
    /// Adaptive Card payload shape that workflow understands, so it works out of the box.
    /// Required. Treat it like a secret.
    /// </summary>
    public required string WebhookUrl { get; init; }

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
    /// (300ms, 600ms, …). Default <c>1</c> — one retry smooths over a single transient
    /// blip so a brief hiccup doesn't show up as a pipeline failure log.
    /// Set to <c>0</c> to disable retries.
    /// </summary>
    public int MaxRetries { get; init; } = 1;

    /// <summary>
    /// Whether to include the exception's <c>ToString()</c> (type, message, stack trace) as a
    /// monospace block in the card. Default <c>true</c>. Turn off if stack traces are considered
    /// too sensitive for the destination channel.
    /// </summary>
    public bool IncludeException { get; init; } = true;

    /// <summary>
    /// Maximum characters kept from the rendered message and the exception text before
    /// truncating with "…". Keeps a single huge event from producing an unreadable card.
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
