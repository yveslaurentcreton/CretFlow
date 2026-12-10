using System.Collections.Frozen;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.Retry;

namespace CretFlow.Api;

// The one place where CretFlow's outbound HTTP clients are registered: a named client per host, and no host beyond
// those REQ-056 lists. A client for another host is added here, with its host on that list, and follows no redirect
// (FollowNoRedirects; ProviderHttpClientTests fails otherwise).
internal static class ProviderHttpClients
{
    public const string MicrosoftLoginHost = "login.microsoftonline.com";
    public const string GoogleOAuthHost = "oauth2.googleapis.com";
    public const string GoogleSignInHost = "accounts.google.com";
    public const string GoogleApiHost = GoogleCalendarApi.Host;
    public const string GraphApiHost = GraphCalendarApi.Host;

    // Set on a request that must be sent once: a code is redeemed once, and the provider refuses a repetition.
    public static readonly HttpRequestOptionsKey<bool> SendOnce = new("CretFlow.SendOnce");

    private static readonly FrozenSet<string> TokenHosts = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, MicrosoftLoginHost, GoogleOAuthHost);

    // The sign-in pages the owner's browser is sent to; CretFlow itself never connects to them.
    private static readonly FrozenSet<string> AuthorizationHosts = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, MicrosoftLoginHost, GoogleSignInHost);

    public static IServiceCollection AddProviderHttpClients(this IServiceCollection services)
    {
        foreach (var host in TokenHosts)
        {
            services.AddHttpClient(ClientName(host), client => client.BaseAddress = new Uri($"https://{host}/"))
                .ConfigurePrimaryHttpMessageHandler((handler, _) => FollowNoRedirects(handler))
                .AddStandardResilienceHandler(ConfigureTokenRequests);
        }

        // The Google connector's Calendar API client, under the name the connector gives it. It writes no request lines:
        // a primary calendar's id is the owner's address, and it is in the path. The events client logs its own failures.
        services.AddHttpClient<IGoogleCalendarListClient, GoogleCalendarListClient>(
                GoogleCalendarApi.HttpClientName,
                client => client.BaseAddress = new Uri($"https://{GoogleApiHost}/"))
            .ConfigurePrimaryHttpMessageHandler((handler, _) => FollowNoRedirects(handler))
            .RemoveAllLoggers()
            .AddStandardResilienceHandler(ConfigureApiRequests);
        services.AddHttpClient<IGoogleCalendarEventsClient, GoogleCalendarEventsClient>(GoogleCalendarApi.HttpClientName);

        // The Microsoft 365 connector's Graph client: one request per mailbox through GraphMailboxGate. Without the
        // factory's request logs, which quote event ids and delta links.
        services.AddHttpClient<IGraphCalendarClient, GraphCalendarClient>(GraphCalendarApi.HttpClientName, client => client.BaseAddress = new Uri($"https://{GraphApiHost}/"))
            .ConfigurePrimaryHttpMessageHandler((handler, _) => FollowNoRedirects(handler))
            .RemoveAllLoggers()
            .AddStandardResilienceHandler(ConfigureGraphRequests);
        return services;
    }

    // Null for an address that is not HTTPS on a token host, so a profile cannot send credentials anywhere else.
    public static string? TokenClientName(Uri tokenEndpoint) =>
        tokenEndpoint.Scheme == Uri.UriSchemeHttps && tokenEndpoint.IsDefaultPort && TokenHosts.Contains(tokenEndpoint.IdnHost)
            ? ClientName(tokenEndpoint.IdnHost.ToLowerInvariant())
            : null;

    // False for an address that is not HTTPS on an authorization host, so a profile cannot send the owner's browser,
    // with the state and the code challenge, anywhere else.
    public static bool IsAuthorizationEndpoint(Uri authorizationEndpoint) =>
        authorizationEndpoint.Scheme == Uri.UriSchemeHttps
            && authorizationEndpoint.IsDefaultPort
            && authorizationEndpoint.UserInfo.Length == 0
            && AuthorizationHosts.Contains(authorizationEndpoint.IdnHost);

    private static string ClientName(string host) => $"CretFlow.{host}";

    // A refresh may be repeated: Microsoft does not revoke a refresh token when it is used, and Google documents no
    // rotation. Retry-After is honoured; OAuth's own transient errors are retried like a 5xx.
    private static void ConfigureTokenRequests(HttpStandardResilienceOptions options)
    {
        options.Retry.ShouldRetryAfterHeader = true;
        options.Retry.ShouldHandle = ShouldRetryAsync;
    }

    // A read may be repeated after a transient failure; a POST is sent once, since a repeated calendars.insert would
    // create a second calendar. A request of the events client is repeated after a 5xx or a timeout whatever its method,
    // and neither repeated nor counted by the circuit breaker after a 4xx, so throttling reaches the node as an answer.
    private static void ConfigureApiRequests(HttpStandardResilienceOptions options)
    {
        options.Retry.ShouldRetryAfterHeader = true;
        options.Retry.DisableForUnsafeHttpMethods();
        var retryCalendarRequest = options.Retry.ShouldHandle;
        options.Retry.ShouldHandle = arguments => IsRepeatableEventsRequest(arguments.Context)
            ? ValueTask.FromResult(IsServerFailureOrTimeout(arguments.Outcome))
            : retryCalendarRequest(arguments);
        var countCalendarRequest = options.CircuitBreaker.ShouldHandle;
        options.CircuitBreaker.ShouldHandle = arguments => IsRepeatableEventsRequest(arguments.Context)
            ? ValueTask.FromResult(IsServerFailureOrTimeout(arguments.Outcome))
            : countCalendarRequest(arguments);
    }

    private static bool IsRepeatableEventsRequest(ResilienceContext context) =>
        context.GetRequestMessage()?.Options.TryGetValue(GoogleCalendarEventsClient.Repeatable, out var repeatable) == true && repeatable;

    private static bool IsServerFailureOrTimeout(Outcome<HttpResponseMessage> outcome) => outcome switch
    {
        { Result: { } response } => (int)response.StatusCode >= 500,
        { Exception: { } exception } => exception is HttpRequestException or Polly.Timeout.TimeoutRejectedException,
        _ => false,
    };

    // Reads are repeated after a 5xx or a timeout, but never after Graph's throttling (429, or 503 with Retry-After):
    // the client returns it as Throttled, and the trigger's wait counts against its run's budget. Throttling does not
    // count towards opening the circuit either.
    private static void ConfigureGraphRequests(HttpStandardResilienceOptions options)
    {
        options.Retry.ShouldHandle = arguments => ValueTask.FromResult(IsTransientGraphFailure(arguments.Outcome));
        options.Retry.DisableForUnsafeHttpMethods();
        options.CircuitBreaker.ShouldHandle = arguments => ValueTask.FromResult(IsTransientGraphFailure(arguments.Outcome));
    }

    // Every provider client follows no redirect: a 307 or 308 would send the body again (a secret, a refresh token, a
    // code), and any redirect the address (an event id, a delta token), to whatever host the answer names, around the
    // host list of REQ-056. The 3xx comes back as it is, and each client reads it as unavailable.
    private static void FollowNoRedirects(HttpMessageHandler handler)
    {
        switch (handler)
        {
            case SocketsHttpHandler sockets:
                sockets.AllowAutoRedirect = false;
                break;
            case HttpClientHandler client:
                client.AllowAutoRedirect = false;
                break;
        }
    }

    private static bool IsTransientGraphFailure(Outcome<HttpResponseMessage> outcome) =>
        HttpClientResiliencePredicates.IsTransient(outcome) && !(outcome.Result is { } response && GraphCalendarApi.IsThrottling(response));

    private static async ValueTask<bool> ShouldRetryAsync(RetryPredicateArguments<HttpResponseMessage> arguments)
    {
        if (arguments.Context.GetRequestMessage()?.Options.TryGetValue(SendOnce, out var sendOnce) == true && sendOnce)
        {
            return false;
        }

        if (HttpClientResiliencePredicates.IsTransient(arguments.Outcome))
        {
            return true;
        }

        return arguments.Outcome.Result is { } response
            && await TokenEndpointAnswers.IsTransientErrorAsync(response, arguments.Context.CancellationToken);
    }
}
