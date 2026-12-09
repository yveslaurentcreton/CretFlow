using CretFlow.Connectors.Google;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace CretFlow.Api.Tests;

// CretFlow talks only to the hosts REQ-056 lists, so the owner can restrict egress to them.
public sealed class ProviderHttpClientTests : IDisposable
{
    // accounts.google.com is only where the browser goes; CretFlow itself never calls it.
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.Ordinal)
    {
        "login.microsoftonline.com",
        "graph.microsoft.com",
        "oauth2.googleapis.com",
        "www.googleapis.com",
    };

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void NamedHttpClients_EveryRegistration_HasAnHttpsBaseAddressOnAnAllowedHost()
    {
        // Arrange
        IServiceCollection? registrations = null;
        using var application = new CretFlowApplication(_directory).WithServices(services => registrations = services);
        application.Start();
        var factory = application.Services.GetRequiredService<IHttpClientFactory>();

        // Act
        var names = registrations!
            .Where(service => service.ServiceType == typeof(IConfigureOptions<HttpClientFactoryOptions>))
            .Select(service => service.ImplementationInstance)
            .OfType<ConfigureNamedOptions<HttpClientFactoryOptions>>()
            .Select(options => options.Name)
            .OfType<string>()
            .Distinct()
            .ToList();
        var baseAddresses = names.ToDictionary(name => name, name => factory.CreateClient(name).BaseAddress);

        // Assert
        Assert.Contains(baseAddresses.Values, address => address?.Host == "login.microsoftonline.com");
        Assert.Contains(baseAddresses.Values, address => address?.Host == "oauth2.googleapis.com");
        Assert.Equal("www.googleapis.com", baseAddresses[GoogleCalendarApi.HttpClientName]?.Host);
        Assert.All(baseAddresses, pair =>
        {
            Assert.True(pair.Value is { Scheme: "https" } address && AllowedHosts.Contains(address.Host), $"The HTTP client {pair.Key} has the base address {pair.Value}.");
        });
    }

    [Fact]
    public void TokenClients_Retries_HonourRetryAfterAndRepeatAPost()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var options = application.Services.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>();

        // Act
        var microsoft = options.Get("CretFlow.login.microsoftonline.com-standard");
        var google = options.Get("CretFlow.oauth2.googleapis.com-standard");

        // Assert
        Assert.All([microsoft, google], resilience =>
        {
            Assert.True(resilience.Retry.ShouldRetryAfterHeader);
            Assert.True(resilience.Retry.MaxRetryAttempts > 0);
        });
    }

    [Fact]
    public async Task CalendarApiClient_Retries_HonourRetryAfterAndRepeatAReadButNeverTheInsert()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var options = application.Services.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>();
        var resilience = options.Get($"{GoogleCalendarApi.HttpClientName}-standard");
        var request = (HttpMethod method) => new Polly.Retry.RetryPredicateArguments<HttpResponseMessage>(
            ResilienceContextPool.Shared.Get(TestContext.Current.CancellationToken),
            Polly.Outcome.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) { RequestMessage = new HttpRequestMessage(method, "https://www.googleapis.com/calendar/v3/calendars") }),
            attemptNumber: 0);

        // Act
        var read = await resilience.Retry.ShouldHandle(request(HttpMethod.Get));
        var insert = await resilience.Retry.ShouldHandle(request(HttpMethod.Post));

        // Assert
        Assert.True(resilience.Retry.ShouldRetryAfterHeader);
        Assert.True(resilience.Retry.MaxRetryAttempts > 0);
        Assert.True(read);
        Assert.False(insert);
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/00000000-0000-0000-0000-000000000001/oauth2/v2.0/authorize", true)]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth", true)]
    [InlineData("http://login.microsoftonline.com/common/oauth2/v2.0/authorize", false)]
    [InlineData("https://login.microsoftonline.com:8443/common/oauth2/v2.0/authorize", false)]
    [InlineData("https://accounts.google.com.example/o/oauth2/v2/auth", false)]
    [InlineData("https://oauth2.googleapis.com/token", false)]
    public void IsAuthorizationEndpoint_SignInPage_IsAllowedOnlyForHttpsOnAnAuthorizationHost(string authorizationEndpoint, bool allowed)
    {
        // Act
        var isAllowed = ProviderHttpClients.IsAuthorizationEndpoint(new Uri(authorizationEndpoint));

        // Assert
        Assert.Equal(allowed, isAllowed);
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/00000000-0000-0000-0000-000000000001/oauth2/v2.0/token", true)]
    [InlineData("https://oauth2.googleapis.com/token", true)]
    [InlineData("http://login.microsoftonline.com/common/oauth2/v2.0/token", false)]
    [InlineData("https://login.microsoftonline.com:8443/common/oauth2/v2.0/token", false)]
    [InlineData("https://login.contoso.example/token", false)]
    [InlineData("https://accounts.google.com/o/oauth2/token", false)]
    public void TokenClientName_TokenEndpoint_IsFoundOnlyForHttpsOnATokenHost(string tokenEndpoint, bool found)
    {
        // Act
        var name = ProviderHttpClients.TokenClientName(new Uri(tokenEndpoint));

        // Assert
        Assert.Equal(found, name is not null);
    }
}
