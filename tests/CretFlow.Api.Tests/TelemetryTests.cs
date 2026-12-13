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
}
