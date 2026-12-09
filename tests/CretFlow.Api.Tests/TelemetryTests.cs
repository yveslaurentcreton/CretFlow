using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace CretFlow.Api.Tests;

public sealed class TelemetryTests : IDisposable
{
    // A flush that hangs must not outlast the wait around it.
    private const int FlushTimeoutMilliseconds = 1000;

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Services_NoOtlpEndpoint_RegisterNoExporter()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var tracing = application.Services.GetService<TracerProvider>();
        var metrics = application.Services.GetService<MeterProvider>();

        // Assert
        Assert.Null(tracing);
        Assert.Null(metrics);
    }

    [Fact]
    public void Services_NoOtlpEndpoint_LogOnlyToTheConsole()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var builtIn = application.Services.GetServices<ILoggerProvider>()
            .Where(provider => provider.GetType().Namespace?.StartsWith("Microsoft.Extensions.Logging", StringComparison.Ordinal) == true)
            .ToList();

        // Assert
        var console = Assert.Single(builtIn);
        Assert.IsType<ConsoleLoggerProvider>(console);
    }

    [Fact]
    public async Task Requests_WithOtlpEndpoint_ReachTheCollectorAsTracesAndMetrics()
    {
        // Arrange
        await using var collector = await OtlpCollectorStub.StartAsync();
        using var application = new CretFlowApplication(_directory)
            .WithSetting("OTEL_EXPORTER_OTLP_ENDPOINT", collector.Endpoint)
            .WithSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf");
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        await FlushUntilReceivedAsync(application, collector, ["/v1/traces", "/v1/metrics"]);
    }

    // The server span ends after the client has its response, so flush until both signals have arrived.
    private static Task FlushUntilReceivedAsync(CretFlowApplication application, OtlpCollectorStub collector, string[] paths) =>
        Eventually.WaitUntilAsync($"{string.Join(" and ", paths)} at the collector", () =>
        {
            application.Services.GetRequiredService<TracerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            application.Services.GetRequiredService<MeterProvider>().ForceFlush(FlushTimeoutMilliseconds);
            return paths.All(collector.ReceivedPaths.Contains);
        });

    // Accepts OTLP over HTTP on a free local port and records which signals arrived.
    private sealed class OtlpCollectorStub : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ConcurrentQueue<string> _paths;

        private OtlpCollectorStub(WebApplication app, ConcurrentQueue<string> paths)
        {
            _app = app;
            _paths = paths;
        }

        public string Endpoint => _app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();

        public IReadOnlyCollection<string> ReceivedPaths => [.. _paths];

        public static async Task<OtlpCollectorStub> StartAsync()
        {
            var paths = new ConcurrentQueue<string>();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.MapPost("/v1/{signal}", (HttpRequest request) =>
            {
                paths.Enqueue(request.Path.Value!);
                return Results.Ok();
            });
            await app.StartAsync(TestContext.Current.CancellationToken);
            return new OtlpCollectorStub(app, paths);
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
