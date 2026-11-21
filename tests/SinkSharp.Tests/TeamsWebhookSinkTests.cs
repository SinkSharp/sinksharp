using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.MicrosoftTeams;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for TeamsWebhookSink — verifies the Adaptive Card payload shape, retry
/// behaviour on a transient failure, and that a persistent failure surfaces as an
/// exception rather than being swallowed silently. No real network calls — HttpClient
/// is backed by a fake handler.
/// </summary>
public sealed class TeamsWebhookSinkTests
{
    private const string WebhookUrl = "https://example.logic.azure.com/workflows/abc/triggers/manual/paths/invoke";

    [Fact]
    public async Task EmitAsync_PostsAdaptiveCard_WithExpectedFields()
    {
        var handler = new FakeHttpMessageHandler();
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions
        {
            WebhookUrl = WebhookUrl,
            HttpClient = new HttpClient(handler),
        });

        await sink.EmitAsync(MakeEvent(LogLevel.Error, "Order {OrderId} failed"), CancellationToken.None);

        handler.Requests.Should().HaveCount(1);
        var (request, body) = handler.Requests[0];
        request.RequestUri.Should().Be(new Uri(WebhookUrl));
        request.Method.Should().Be(HttpMethod.Post);
        body.Should().Contain("Order {OrderId} failed");
        body.Should().Contain("AdaptiveCard");
        body.Should().Contain("application/vnd.microsoft.card.adaptive");
        body.Should().Contain("ERROR");
    }

    [Fact]
    public async Task EmitAsync_IncludesException_WhenPresentAndEnabled()
    {
        var handler = new FakeHttpMessageHandler();
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions
        {
            WebhookUrl = WebhookUrl,
            HttpClient = new HttpClient(handler),
        });

        await sink.EmitAsync(
            MakeEvent(LogLevel.Critical, "Unhandled", new InvalidOperationException("boom")),
            CancellationToken.None);

        var (_, body) = handler.Requests[0];
        body.Should().Contain("InvalidOperationException");
        body.Should().Contain("boom");
    }

    [Fact]
    public async Task EmitAsync_OmitsException_WhenIncludeExceptionIsFalse()
    {
        var handler = new FakeHttpMessageHandler();
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions
        {
            WebhookUrl = WebhookUrl,
            IncludeException = false,
            HttpClient = new HttpClient(handler),
        });

        await sink.EmitAsync(
            MakeEvent(LogLevel.Critical, "Unhandled", new InvalidOperationException("boom")),
            CancellationToken.None);

        var (_, body) = handler.Requests[0];
        body.Should().NotContain("InvalidOperationException");
    }

    [Fact]
    public async Task EmitAsync_RetriesOnce_ThenSucceeds()
    {
        var flaky = new FlakyResponder(failuresBeforeSuccess: 1);
        var handler = new FakeHttpMessageHandler(flaky.Respond);
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions
        {
            WebhookUrl = WebhookUrl,
            MaxRetries = 1,
            HttpClient = new HttpClient(handler),
        });

        var act = async () => await sink.EmitAsync(MakeEvent(LogLevel.Error, "transient blip"), CancellationToken.None);
        await act.Should().NotThrowAsync();
        handler.Requests.Should().HaveCount(2, "the first attempt failed and the sink retried once");
    }

    [Fact]
    public async Task EmitAsync_ThrowsAfterExhaustingRetries_SoPipelineCanLogIt()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions
        {
            WebhookUrl = WebhookUrl,
            MaxRetries = 1,
            HttpClient = new HttpClient(handler),
        });

        var act = async () => await sink.EmitAsync(MakeEvent(LogLevel.Error, "persistent outage"), CancellationToken.None);
        await act.Should().ThrowAsync<HttpRequestException>();
        handler.Requests.Should().HaveCount(2, "one initial attempt plus one retry, both failing");
    }

    [Fact]
    public async Task EmitAsync_TruncatesLongMessages()
    {
        var handler = new FakeHttpMessageHandler();
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions
        {
            WebhookUrl = WebhookUrl,
            MaxFieldLength = 50,
            HttpClient = new HttpClient(handler),
        });

        await sink.EmitAsync(MakeEvent(LogLevel.Error, new string('x', 500)), CancellationToken.None);

        var (_, body) = handler.Requests[0];
        body.Should().Contain("…");
    }

    [Fact]
    public void Constructor_Throws_WhenWebhookUrlIsMissing()
    {
        var act = () => new TeamsWebhookSink(new TeamsWebhookSinkOptions { WebhookUrl = "" });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Name_IsTeams()
    {
        new TeamsWebhookSink(new TeamsWebhookSinkOptions { WebhookUrl = WebhookUrl }).Name.Should().Be("Teams");
    }

    [Fact]
    public async Task FlushAsync_IsNoOp()
    {
        var sink = new TeamsWebhookSink(new TeamsWebhookSinkOptions { WebhookUrl = WebhookUrl });
        var act = async () => await sink.FlushAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    // RenderedMessage is set by the formatter on the drainer thread (internal set) and is
    // empty on a LogEvent built directly like this, outside the real pipeline — the sink
    // falls back to MessageTemplate in that case, which is what these assertions see.
    private static LogEvent MakeEvent(LogLevel level, string msg, Exception? ex = null)
        => new(level, msg, [], ex, "SinkSharp.Tests.MyService");
}
