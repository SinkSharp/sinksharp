using System.Net;

namespace SinkSharp.Tests;

/// <summary>
/// Minimal fake <see cref="HttpMessageHandler"/> for webhook-sink tests — records every
/// request it sees and returns a configurable canned response, with no real network I/O.
/// No external mocking library needed for this.
/// </summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage>? responder = null)
    {
        _responder = responder ?? (_ => new HttpResponseMessage(HttpStatusCode.OK));
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        return _responder(request);
    }
}

/// <summary>
/// Responder that fails a fixed number of times (returning 500) before succeeding —
/// used to exercise a sink's retry path deterministically.
/// </summary>
internal sealed class FlakyResponder
{
    private int _remainingFailures;
    public FlakyResponder(int failuresBeforeSuccess) => _remainingFailures = failuresBeforeSuccess;

    public HttpResponseMessage Respond(HttpRequestMessage _)
    {
        if (_remainingFailures > 0)
        {
            _remainingFailures--;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }
        return new HttpResponseMessage(HttpStatusCode.OK);
    }
}
