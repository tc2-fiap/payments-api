using System.Net;

namespace FiapGames.Payments.Tests.TestSupport;

// Minimal stand-in for HttpMessageHandler so gateway tests don't need a
// real HTTP mocking package — records every request and replays queued
// responses in order.
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    public List<HttpRequestMessage> Requests { get; } = [];

    public FakeHttpMessageHandler Enqueue(HttpStatusCode statusCode, string content)
    {
        _responses.Enqueue(_ => new HttpResponseMessage(statusCode) { Content = new StringContent(content) });
        return this;
    }

    public FakeHttpMessageHandler EnqueueThrow(Exception exception)
    {
        _responses.Enqueue(_ => throw exception);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (_responses.Count == 0)
            throw new InvalidOperationException("No queued response for request: " + request.RequestUri);

        return Task.FromResult(_responses.Dequeue()(request));
    }

    public HttpClient ToHttpClient(Uri baseAddress) => new(this) { BaseAddress = baseAddress };
}
