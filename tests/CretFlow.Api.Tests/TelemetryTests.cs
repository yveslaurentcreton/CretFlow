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
using OpenTelemetry;
using OpenTelemetry.Logs;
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

    [Fact]
    public async Task Logs_WithOtlpEndpoint_ReachTheCollectorWithoutTheSetupCode()
    {
        // Arrange
        await using var collector = await OtlpCollectorStub.StartAsync();
        using var application = new CretFlowApplication(_directory)
            .WithSetting("OTEL_EXPORTER_OTLP_ENDPOINT", collector.Endpoint)
            .WithSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf");

        // Act
        var setupCode = application.AnnouncedSetupCode();

        // Assert
        await Eventually.WaitUntilAsync("/v1/logs at the collector", () =>
        {
            application.Services.GetRequiredService<LoggerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            return collector.ReceivedPaths.Contains("/v1/logs");
        });
        var exported = collector.Bodies("/v1/logs");
        Assert.Contains(exported, body => body.Contains("database migrations", StringComparison.Ordinal));
        Assert.DoesNotContain(exported, body => body.Contains(setupCode, StringComparison.Ordinal));
        Assert.DoesNotContain(exported, body => body.Contains(CretFlowApplication.SetupCodeLogCategory, StringComparison.Ordinal));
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
}
