using System.Collections.Concurrent;

namespace CretFlow.Api.Tests;

// Records every response a browser receives, with its headers and body, for tests that search them.
internal sealed class ResponseCapture : DelegatingHandler
{
    private readonly ConcurrentQueue<string> _responses = new();

    public IReadOnlyList<string> Responses => [.. _responses];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        _responses.Enqueue($"{request.Method} {request.RequestUri} {(int)response.StatusCode}\n{response.Headers}{response.Content.Headers}\n{body}");
        return response;
    }
}
