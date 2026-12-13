using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// Accepts OTLP over HTTP on a free local port and records which signals arrived.
internal sealed class OtlpCollectorStub : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<string> _paths;
    private readonly ConcurrentQueue<(string Path, string Body)> _bodies;

    private OtlpCollectorStub(WebApplication app, ConcurrentQueue<string> paths, ConcurrentQueue<(string Path, string Body)> bodies)
    {
        _app = app;
        _paths = paths;
        _bodies = bodies;
    }

    public string Endpoint => _app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();

    public IReadOnlyCollection<string> ReceivedPaths => [.. _paths];

    // Protobuf keeps strings as UTF-8 bytes, so a text search over the body finds what was exported.
    public IReadOnlyList<string> Bodies(string path) => [.. _bodies.Where(body => body.Path == path).Select(body => body.Body)];

    public static async Task<OtlpCollectorStub> StartAsync()
    {
        var paths = new ConcurrentQueue<string>();
        var bodies = new ConcurrentQueue<(string Path, string Body)>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapPost("/v1/{signal}", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body, System.Text.Encoding.UTF8);
            bodies.Enqueue((request.Path.Value!, await reader.ReadToEndAsync()));
            paths.Enqueue(request.Path.Value!);
            return Results.Ok();
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new OtlpCollectorStub(app, paths, bodies);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
