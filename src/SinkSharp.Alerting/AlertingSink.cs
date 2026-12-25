using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Alerting;

/// <summary>
/// Watches every event it receives against a set of <see cref="AlertRule"/>s and, when a rule's
/// threshold is crossed within its window, forwards one synthetic alert event to a delivery sink
/// — typically <c>SinkSharp.Sinks.Slack</c>'s <c>SlackWebhookSink</c> or
/// <c>SinkSharp.Sinks.MicrosoftTeams</c>'s <c>TeamsWebhookSink</c>, but any <see cref="ISink"/>
/// works.
/// </summary>
/// <remarks>
/// <para>
/// Wire it in like any other sink: <c>builder.WriteTo(new AlertingSink(deliverySink, rules))</c>.
/// Give it its own minimum level via the two-argument <c>WriteTo</c> overload if a rule's
/// <see cref="AlertRule.Predicate"/> only ever matters above some severity — that saves the
/// per-rule predicate check on events you already know can never match.
/// </para>
/// <para>
/// The alert event this sink builds carries a fully-formed message in
/// <see cref="LogEvent.MessageTemplate"/> and an empty <see cref="LogEvent.RenderedMessage"/> —
/// it is handed straight to the delivery sink's <c>EmitAsync</c>, bypassing
/// <c>LogPipeline</c>'s formatter stage entirely. This relies on the delivery sink falling back
/// to <see cref="LogEvent.MessageTemplate"/> when <see cref="LogEvent.RenderedMessage"/> is
/// empty, which is exactly the documented, existing fallback both
/// <c>SlackWebhookSink.EffectiveMessage</c> and <c>TeamsWebhookSink.EffectiveMessage</c> already
/// implement for this reason (a minimal custom pipeline, or a direct <c>EmitAsync</c> call in a
/// test, are the other cases that fallback covers).
/// </para>
/// <para>
/// <b>Known limitation:</b> if <c>LogPipeline</c> retries a cancelled-in-flight
/// <see cref="EmitAsync"/> call during shutdown (see
/// <see cref="ISink.SupportsSafeShutdownRetry"/>), a rule's sliding window can double-count the
/// one event that was in flight when cancellation happened. At most this means an alert can fire
/// one event earlier than its configured threshold strictly requires, only in that shutdown
/// race, and only for whichever single event was mid-flight — never a duplicate delivery of an
/// already-fired alert, and never affects ordinary (non-shutdown) operation.
/// </para>
/// </remarks>
public sealed class AlertingSink : ISink, IAsyncDisposable
{
    private readonly ISink _delivery;
    private readonly AlertRule[] _rules;
    private readonly RuleState[] _state;

    /// <summary>
    /// Creates an alerting sink that evaluates <paramref name="rules"/> against every event it
    /// receives and delivers a fired alert through <paramref name="delivery"/>.
    /// </summary>
    /// <param name="delivery">
    /// The sink an alert is sent to once a rule fires — e.g. a <c>SlackWebhookSink</c> or
    /// <c>TeamsWebhookSink</c>. Ownership (and disposal, if it implements
    /// <see cref="IAsyncDisposable"/>) is handed to this <see cref="AlertingSink"/>: disposing
    /// this sink disposes <paramref name="delivery"/> too.
    /// </param>
    /// <param name="rules">
    /// One or more rules to evaluate. Rule <see cref="AlertRule.Name"/>s should be unique —
    /// two rules sharing a name just means two independent windows feeding the same name into
    /// alert messages, which is confusing but not an error.
    /// </param>
    public AlertingSink(ISink delivery, IEnumerable<AlertRule> rules)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(rules);

        _delivery = delivery;
        _rules    = rules.ToArray();
        if (_rules.Length == 0)
            throw new ArgumentException("At least one AlertRule is required.", nameof(rules));

        _state = new RuleState[_rules.Length];
        for (var i = 0; i < _state.Length; i++)
            _state[i] = new RuleState();
    }

    /// <inheritdoc/>
    public string Name => $"Alerting({_delivery.Name})";

    /// <summary>
    /// Forwards <see cref="ISink.SupportsSafeShutdownRetry"/> from the delivery sink: whether a
    /// retry of this sink's <see cref="EmitAsync"/> after a cancelled-in-flight call risks a
    /// duplicate alert depends entirely on whether the delivery sink itself can be safely retried
    /// (see the known limitation in this type's remarks for the separate, rule-window-only
    /// double-count case, which applies regardless of this value).
    /// </summary>
    public bool SupportsSafeShutdownRetry => _delivery.SupportsSafeShutdownRetry;

    /// <inheritdoc/>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        for (var i = 0; i < _rules.Length; i++)
        {
            var rule  = _rules[i];
            if (!rule.Predicate(logEvent))
                continue;

            var state = _state[i];
            AlertFire? fire = null;

            lock (state.Gate)
            {
                state.Hits.Enqueue(logEvent.Timestamp);
                TrimWindow(state.Hits, logEvent.Timestamp, rule.Window);

                if (logEvent.Timestamp >= state.CooldownUntil && state.Hits.Count >= rule.Threshold)
                {
                    var firstHit = state.Hits.Peek();
                    fire = new AlertFire(state.Hits.Count, firstHit);

                    // Reset so the next window starts fresh instead of immediately re-firing on
                    // the very next matching event once the cooldown elapses.
                    state.Hits.Clear();
                    state.CooldownUntil = logEvent.Timestamp + rule.Cooldown;
                }
            }

            if (fire is { } f)
                await DeliverAsync(rule, logEvent, f, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default) => _delivery.FlushAsync(ct);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_delivery is IAsyncDisposable disposable)
            await disposable.DisposeAsync().ConfigureAwait(false);
    }

    private async ValueTask DeliverAsync(AlertRule rule, LogEvent trigger, AlertFire fire, CancellationToken ct)
    {
        var span    = trigger.Timestamp - fire.FirstHit;
        var message =
            $"Alert \"{rule.Name}\" fired: {fire.Count} matching event(s) in {FormatSpan(span)} " +
            $"(threshold {rule.Threshold} within {FormatSpan(rule.Window)}). " +
            $"Last match: {EffectiveMessage(trigger)}";

        var alertEvent = new LogEvent(
            level:           trigger.Level,
            messageTemplate: message,
            properties:      [],
            exception:       trigger.Exception,
            category:        $"SinkSharp.Alerting/{rule.Name}");

        // Deliberately not caught here — LogPipeline already isolates per-sink failures via
        // OnSinkFailure/SinkFailureCount, and this call is itself inside that same sink's
        // EmitAsync from the pipeline's point of view. Swallowing it here would just hide a
        // broken delivery sink from that existing diagnostic.
        await _delivery.EmitAsync(alertEvent, ct).ConfigureAwait(false);
    }

    private static string EffectiveMessage(LogEvent e) =>
        string.IsNullOrEmpty(e.RenderedMessage) ? e.MessageTemplate : e.RenderedMessage;

    private static void TrimWindow(Queue<DateTimeOffset> hits, DateTimeOffset now, TimeSpan window)
    {
        var cutoff = now - window;
        while (hits.Count > 0 && hits.Peek() < cutoff)
            hits.Dequeue();
    }

    private static string FormatSpan(TimeSpan span) => span switch
    {
        { TotalSeconds: < 60 } => $"{span.TotalSeconds:0}s",
        { TotalMinutes: < 60 } => $"{span.TotalMinutes:0}m",
        _                      => $"{span.TotalHours:0.0}h",
    };

    private sealed class RuleState
    {
        public readonly object Gate = new();
        public readonly Queue<DateTimeOffset> Hits = new();
        public DateTimeOffset CooldownUntil = DateTimeOffset.MinValue;
    }

    private readonly record struct AlertFire(int Count, DateTimeOffset FirstHit);
}
