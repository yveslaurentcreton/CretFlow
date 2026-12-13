using System.Text.RegularExpressions;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;

namespace CretFlow.Api.Tests;

// The API in memory on the data and keys directories of one test.
internal sealed partial class CretFlowApplication(TestDirectory directory) : WebApplicationFactory<Program>
{
    public const string SetupCodeLogCategory = "CretFlow.SetupCode";
    public const string StartStoppedPrefix = "CretFlow did not start: ";

    private readonly TestDirectory _directory = directory;
    public const string PublicUrl = "https://cretflow.contoso.example/";

    private readonly Dictionary<string, string?> _settings = new() { ["CRETFLOW_PUBLIC_URL"] = PublicUrl };
    private readonly List<Action<IServiceCollection>> _serviceChanges = [];

    public LogCapture Logs { get; } = new();

    public CretFlowApplication WithSetting(string name, string? value)
    {
        _settings[name] = value;
        return this;
    }

    public CretFlowApplication WithServices(Action<IServiceCollection> change)
    {
        _serviceChanges.Add(change);
        return this;
    }

    // The test profile in place of every connector's own, so no test depends on a real provider.
    public CretFlowApplication WithSyntheticProfiles() => WithServices(SyntheticAuthorizationProfile.ReplaceProfiles);

    public CretFlowApplication WithSyntheticProfiles(Func<string, SyntheticAuthorizationProfile> create) =>
        WithServices(services => SyntheticAuthorizationProfile.ReplaceProfiles(services, create));

    // The fake answers every outbound request of the application, with retries that do not wait.
    public CretFlowApplication WithTokenEndpoint(FakeTokenEndpoint tokenEndpoint) => WithServices(services =>
    {
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(tokenEndpoint.CreateHandler));
        services.ConfigureAll<HttpStandardResilienceOptions>(resilience => resilience.Retry.Delay = TimeSpan.Zero);
    });

    // The fake answers the Google connector's Calendar API client; the token endpoint's fake, if any, every other one.
    public CretFlowApplication WithGoogleCalendar(FakeGoogleCalendar calendar) => WithServices(services =>
        services.AddHttpClient(GoogleCalendarApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(calendar.CreateHandler));

    // The fake answers the Microsoft 365 connector's Graph client, with retries that do not wait.
    public CretFlowApplication WithGraphCalendar(FakeGraphCalendar calendar) => WithServices(services =>
    {
        services.AddHttpClient(GraphCalendarApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(calendar.CreateHandler);
        services.Configure<HttpStandardResilienceOptions>($"{GraphCalendarApi.HttpClientName}-standard", resilience => resilience.Retry.Delay = TimeSpan.Zero);
    });

    public CretFlowApplication WithTimeProvider(TimeProvider timeProvider)
    {
        _serviceChanges.Add(services => services.AddSingleton(timeProvider));
        return this;
    }

    // For a test that drives a part itself and must not race the hosted service that drives it as well.
    public CretFlowApplication WithoutHostedService<TService>()
        where TService : IHostedService
    {
        _serviceChanges.Add(services => services.Remove(services.Single(service => service.ImplementationType == typeof(TService))));
        return this;
    }

    // For a test that counts or excludes what the application logs while it runs: no hosted service works on its own
    // schedule beside it (the lease renewal, the daily backup, the checks and the cleanups), except those it keeps. Each
    // of them writes log entries of its own, such as the first daily backup of a fresh data directory, at a moment
    // that depends on the thread pool and on the disk, not on the test.
    public CretFlowApplication WithoutPeriodicServices(params Type[] keep)
    {
        _serviceChanges.Add(services =>
        {
            var periodic = services.Where(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType?.IsSubclassOf(typeof(PeriodicBackgroundService)) == true && !keep.Contains(service.ImplementationType)).ToList();
            Assert.NotEmpty(periodic);
            foreach (var service in periodic)
            {
                services.Remove(service);
            }
        });
        return this;
    }

    public void Start() => _ = Services;

    // The setup code as the owner reads it: from the log line of this start that announces it.
    public string AnnouncedSetupCode()
    {
        Start();
        var announcement = Assert.Single(Logs.Entries, entry => entry.Category == SetupCodeLogCategory);
        return SetupCodePattern().Match(announcement.Message).Value;
    }

    // The host logs why it did not start before the entry point ends and disposes it. Only a logged reason counts:
    // an exception that ends the entry point unlogged leaves the owner a stack trace instead of the message, and
    // whether it reaches the test at all depends on which thread is first.
    public Exception StartFailure()
    {
        Assert.NotNull(Record.Exception(Start));
        var reason = Logs.Entries.LastOrDefault(entry => entry.Exception is not null && entry.Level >= LogLevel.Error)?.Exception;
        Assert.NotNull(reason);
        Assert.Contains(Logs.Entries, entry => entry.Level == LogLevel.Critical && entry.Message.StartsWith(StartStoppedPrefix, StringComparison.Ordinal));
        return reason;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CRETFLOW_DATA_DIR", _directory.DataDirectory);
        builder.UseSetting("CRETFLOW_KEYS_DIR", _directory.KeysDirectory);
        // Tests never depend on whether the frontend was built into the API's own web root:
        // they serve their own, and skip the development manifest that points at the real one.
        builder.UseWebRoot(_directory.WebRootDirectory);
        builder.UseSetting(WebHostDefaults.StaticWebAssetsKey, Path.Combine(_directory.Root, "no-static-web-assets.json"));
        foreach (var (name, value) in _settings)
        {
            builder.UseSetting(name, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            // No test reaches a real host: an outbound request without a fake fails, unless it stays on this machine.
            services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => new OfflineHandler()));
            services.AddSingleton<IHostLifetime, TestLifetime>();
            foreach (var change in _serviceChanges)
            {
                change(services);
            }
        });
    }

    private sealed class OfflineHandler() : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri?.IsLoopback == true
                ? base.SendAsync(request, cancellationToken)
                : throw new InvalidOperationException($"A test sent a request to {request.RequestUri?.IdnHost} without a fake to answer it.");
    }

    // The application stops when its test disposes it, never on a stop signal to the test process. The console
    // lifetime would stop every application that runs at that moment, and the in-memory server, unlike Kestrel, does
    // not wait for the requests in flight: a request halfway would find its services disposed and answer 500.
    private sealed class TestLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [GeneratedRegex("[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}")]
    private static partial Regex SetupCodePattern();
}
