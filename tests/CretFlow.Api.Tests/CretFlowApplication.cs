using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
            foreach (var change in _serviceChanges)
            {
                change(services);
            }
        });
    }

    [GeneratedRegex("[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}")]
    private static partial Regex SetupCodePattern();
}
