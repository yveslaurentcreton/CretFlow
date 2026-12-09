using CretFlow.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The host's request lines quote the redirect's code and state (REQ-054). They stay below every logging provider's
// level whatever the configuration raises: for a provider by its alias or its type name, for the category or a
// wildcard that matches it, and by default. The console and OpenTelemetry providers are stood in for by providers
// with their aliases, since rules select a provider by alias or by type name; the test host's own LogCapture by its
// type name.
public sealed class RequestLineLoggingTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly ConsoleStandIn _console = new();
    private readonly OpenTelemetryStandIn _openTelemetry = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("Information")]
    [InlineData("Trace")]
    public async Task Callback_ConfigurationThatRaisesTheRequestLinesForEachProvider_LogsNeitherTheCodeNorTheState(string level)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock)
            .WithServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(_console);
                services.AddSingleton<ILoggerProvider>(_openTelemetry);
            });
        foreach (var provider in new[] { "Console", "OpenTelemetry", typeof(LogCapture).FullName })
        {
            application
                .WithSetting($"Logging:{provider}:LogLevel:Default", level)
                .WithSetting($"Logging:{provider}:LogLevel:Microsoft.AspNetCore", level)
                .WithSetting($"Logging:{provider}:LogLevel:{HostSetup.RequestLineLogCategory}", level)
                .WithSetting($"Logging:{provider}:LogLevel:{HostSetup.RequestLineLogCategory}*", level);
        }

        application
            .WithSetting("Logging:LogLevel:Default", level)
            .WithSetting($"Logging:LogLevel:{HostSetup.RequestLineLogCategory}", level);
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);

        // Act
        var (completed, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        string[] forbidden = [completed.State, .. _tokenEndpoint.IssuedAndReceivedValues];
        foreach (var entries in new[] { _console.Entries, _openTelemetry.Entries, application.Logs.Entries })
        {
            Assert.Contains(entries, entry => entry.Category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) && entry.Level == LogLevel.Information);
            Assert.DoesNotContain(entries, entry => entry.Category == HostSetup.RequestLineLogCategory && entry.Level < LogLevel.Warning);
            foreach (var value in forbidden)
            {
                Assert.DoesNotContain(entries, entry => entry.Message.Contains(value, StringComparison.Ordinal));
            }
        }
    }

    [ProviderAlias("Console")]
    private sealed class ConsoleStandIn : CapturingProvider;

    [ProviderAlias("OpenTelemetry")]
    private sealed class OpenTelemetryStandIn : CapturingProvider;

    private abstract class CapturingProvider : ILoggerProvider
    {
        private readonly LogCapture _capture = new();

        public IReadOnlyList<CapturedLog> Entries => _capture.Entries;

        public ILogger CreateLogger(string categoryName) => _capture.CreateLogger(categoryName);

        public void Dispose() => _capture.Dispose();
    }
}
