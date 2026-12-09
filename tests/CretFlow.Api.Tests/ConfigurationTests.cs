using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Tests;

public sealed class ConfigurationTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Start_NoPublicUrl_StopsNamingTheVariable()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSetting("CRETFLOW_PUBLIC_URL", null);

        // Act
        var exception = Assert.IsType<OptionsValidationException>(application.StartFailure());

        // Assert
        var failure = Assert.Single(exception.Failures);
        Assert.Contains("CRETFLOW_PUBLIC_URL is required", failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cretflow")]
    [InlineData("ftp://cretflow.contoso.example")]
    [InlineData("https://cretflow.contoso.example/?tenant=contoso")]
    public void Start_PublicUrlNotAnAbsoluteHttpUrl_StopsSayingWhatIsExpected(string publicUrl)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSetting("CRETFLOW_PUBLIC_URL", publicUrl);

        // Act
        var exception = Assert.IsType<OptionsValidationException>(application.StartFailure());

        // Assert
        var failure = Assert.Single(exception.Failures);
        Assert.Contains("CRETFLOW_PUBLIC_URL must be an absolute http or https URL", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_TrustedProxyNotAnAddress_StopsNamingTheVariable()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSetting("CRETFLOW_TRUSTED_PROXIES", "192.0.2.1, proxy.contoso.example");

        // Act
        var exception = Assert.IsType<OptionsValidationException>(application.StartFailure());

        // Assert
        var failure = Assert.Single(exception.Failures);
        Assert.Contains("CRETFLOW_TRUSTED_PROXIES", failure, StringComparison.Ordinal);
        Assert.Contains("'proxy.contoso.example'", failure, StringComparison.Ordinal);
    }

    // REQ-062: the same clean stop as for other invalid values, exit code 1 and a line that names the variable.
    // Built without the test host, like the empty data directory below: the data options are read while the host collects its services.
    [Theory]
    [InlineData("CRETFLOW_MIGRATE_ON_START")]
    [InlineData("CRETFLOW_DEMO")]
    public async Task RunCretFlow_SwitchNotABoolean_ReturnsOneAndLogsTheVariable(string variable)
    {
        // Arrange
        var logs = new LogCapture();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CRETFLOW_PUBLIC_URL"] = CretFlowApplication.PublicUrl,
            ["CRETFLOW_DATA_DIR"] = _directory.DataDirectory,
            ["CRETFLOW_KEYS_DIR"] = _directory.KeysDirectory,
            [variable] = "maybe",
        });
        builder.AddCretFlow();
        builder.Logging.AddProvider(logs);
        await using var app = builder.Build();

        // Act
        var exitCode = await app.RunCretFlowAsync();

        // Assert
        Assert.Equal(1, exitCode);
        var stopped = Assert.Single(logs.Entries, entry => entry.Level == LogLevel.Critical);
        Assert.StartsWith("CretFlow did not start: ", stopped.Message, StringComparison.Ordinal);
        Assert.Contains($"{variable} must be true or false; 'maybe' is not.", stopped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("true", true)]
    public void MigrateOnStart_SwitchValue_IsReadAsABoolean(string? value, bool expected)
    {
        // Arrange
        var options = new CretFlow.Api.Data.DataOptions { MigrateOnStartValue = value };

        // Act
        var migrateOnStart = options.MigrateOnStart();

        // Assert
        Assert.Equal(expected, migrateOnStart);
    }

    // Built without the test host: Data Protection reads the data options while the host collects its services,
    // and the test host cannot stop a host that failed that early.
    [Fact]
    public async Task Start_EmptyDataDirectory_StopsNamingTheVariable()
    {
        // Arrange
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CRETFLOW_PUBLIC_URL"] = CretFlowApplication.PublicUrl,
            ["CRETFLOW_DATA_DIR"] = "",
            ["CRETFLOW_KEYS_DIR"] = _directory.KeysDirectory,
        });
        builder.AddCretFlow();
        await using var app = builder.Build();

        // Act
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains("CRETFLOW_DATA_DIR", Assert.Single(exception.Failures), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://cretflow.contoso.example", "https://cretflow.contoso.example/", "https://cretflow.contoso.example/oauth/callback")]
    [InlineData("http://localhost:8080/", "http://localhost:8080/", "http://localhost:8080/oauth/callback")]
    [InlineData("https://apps.fabrikam.example/cretflow", "https://apps.fabrikam.example/cretflow/", "https://apps.fabrikam.example/cretflow/oauth/callback")]
    public async Task GetPublicUrl_ValidConfiguration_ReturnsTheEffectiveUrlAndTheRedirectUri(string configured, string expectedUrl, string expectedRedirectUri)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSetting("CRETFLOW_PUBLIC_URL", configured);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/api/settings/public-url", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PublicUrlBody>(TestContext.Current.CancellationToken);
        Assert.Equal(new PublicUrlBody(expectedUrl, expectedRedirectUri), body);
    }

    [Fact]
    public void ForwardedHeaders_TrustedProxies_AreTheOnlyTrustedSources()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSetting("CRETFLOW_TRUSTED_PROXIES", "192.0.2.1, 127.0.0.0/8");

        // Act
        var forwarded = application.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        // Assert
        Assert.Equal([IPAddress.Parse("192.0.2.1")], forwarded.KnownProxies);
        Assert.Equal([System.Net.IPNetwork.Parse("127.0.0.0/8")], forwarded.KnownIPNetworks);
    }

    [Fact]
    public void ForwardedHeaders_NoTrustedProxies_TrustNoSource()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var forwarded = application.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        // Assert
        Assert.Empty(forwarded.KnownProxies);
        Assert.Empty(forwarded.KnownIPNetworks);
    }

    private sealed record PublicUrlBody(string PublicUrl, string RedirectUri);
}
