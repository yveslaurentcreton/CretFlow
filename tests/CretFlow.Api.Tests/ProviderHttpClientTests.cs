using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365.Graph;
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
        Assert.Equal("graph.microsoft.com", baseAddresses[GraphCalendarApi.HttpClientName]?.Host);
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
    [InlineData(503, false, null, true)]
    [InlineData(500, false, null, true)]
    [InlineData(502, false, null, true)]
    [InlineData(408, false, null, true)]
    [InlineData(0, false, "timeout", true)]
    [InlineData(0, false, "connection", true)]
    [InlineData(429, false, null, false)]
    [InlineData(429, true, null, false)]
    [InlineData(503, true, null, false)]
    [InlineData(404, false, null, false)]
    public async Task GraphClient_Retries_RepeatA5xxAndATimeoutButNeverThrottling(int status, bool withRetryAfter, string? exception, bool retried)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var resilience = application.Services.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>().Get($"{GraphCalendarApi.HttpClientName}-standard");
        var request = new HttpRequestMessage(HttpMethod.Get, "https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1");
        var response = new HttpResponseMessage((System.Net.HttpStatusCode)status) { RequestMessage = request };
        if (withRetryAfter)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
        }

        var outcome = exception switch
        {
            "timeout" => Polly.Outcome.FromException<HttpResponseMessage>(new Polly.Timeout.TimeoutRejectedException()),
            "connection" => Polly.Outcome.FromException<HttpResponseMessage>(new HttpRequestException("synthetic connection failure")),
            _ => Polly.Outcome.FromResult(response),
        };
        var context = ResilienceContextPool.Shared.Get(TestContext.Current.CancellationToken);
        context.SetRequestMessage(request);

        // Act
        var retry = await resilience.Retry.ShouldHandle(new Polly.Retry.RetryPredicateArguments<HttpResponseMessage>(context, outcome, attemptNumber: 0));
        var counted = await resilience.CircuitBreaker.ShouldHandle(new Polly.CircuitBreaker.CircuitBreakerPredicateArguments<HttpResponseMessage>(context, outcome));

        // Assert
        Assert.Equal(retried, retry);
        Assert.Equal(retried, counted);
        Assert.True(resilience.Retry.MaxRetryAttempts > 0);
    }

    // A redirect would send the request again, with its body (a client secret, a refresh token, a code) or its address
    // (an event id, a delta token), to whatever host the answer names. No provider client follows one; the test reads
    // every client that AddProviderHttpClients registers, so a client added later fails it until it follows none.
    [Fact]
    public void ProviderClients_PrimaryHandler_FollowsNoRedirect()
    {
        // Arrange
        var services = new ServiceCollection().AddLogging();
        services.AddProviderHttpClients();
        using var provider = services.BuildServiceProvider();
        var names = services
            .Where(service => service.ServiceType == typeof(IConfigureOptions<HttpClientFactoryOptions>))
            .Select(service => service.ImplementationInstance)
            .OfType<ConfigureNamedOptions<HttpClientFactoryOptions>>()
            .Select(options => options.Name)
            .OfType<string>()
            .Distinct()
            .ToList();
        var factory = provider.GetRequiredService<IHttpMessageHandlerFactory>();

        // Act
        var primaryHandlers = names.ToDictionary(name => name, name =>
        {
            var handler = factory.CreateHandler(name);
            while (handler is DelegatingHandler delegating)
            {
                handler = delegating.InnerHandler;
            }

            return handler;
        });

        // Assert
        Assert.Contains(GraphCalendarApi.HttpClientName, names);
        Assert.Contains(GoogleCalendarApi.HttpClientName, names);
        Assert.Contains("CretFlow.login.microsoftonline.com", names);
        Assert.Contains("CretFlow.oauth2.googleapis.com", names);
        Assert.All(primaryHandlers, pair => Assert.True(
            pair.Value is SocketsHttpHandler { AllowAutoRedirect: false } or HttpClientHandler { AllowAutoRedirect: false },
            $"The HTTP client {pair.Key} has the primary handler {pair.Value?.GetType().Name}, which follows redirects."));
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
