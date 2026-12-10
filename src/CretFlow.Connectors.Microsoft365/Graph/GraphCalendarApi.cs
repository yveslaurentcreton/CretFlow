using System.Net;

namespace CretFlow.Connectors.Microsoft365.Graph;

// Where Microsoft Graph is: the host registers its HTTP client under this name with this base address, beside its
// other provider clients, and asks IsThrottling which answers its resilience handler must not repeat.
public static class GraphCalendarApi
{
    public const string Host = "graph.microsoft.com";
    public const string HttpClientName = "CretFlow." + Host;

    // Prefer: odata.maxpagesize on the delta, and $top on instances.
    public const int PageSize = 100;

    // Graph's own advice when a throttling answer names no wait.
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(30);

    public static Uri BaseAddress { get; } = new($"https://{Host}/");

    // 429, and 503 with Retry-After: the caller waits through its run's budget, so the handler returns them at once.
    public static bool IsThrottling(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.TooManyRequests
            || (response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter is not null);

    // A next, delta or instances link is followed only over HTTPS to Graph itself, so the access token goes nowhere else.
    public static bool IsGraphLink(GraphLink link) =>
        link.Address is var address
            && address.IsAbsoluteUri
            && address.Scheme == Uri.UriSchemeHttps
            && address.IsDefaultPort
            && address.UserInfo.Length == 0
            && string.Equals(address.IdnHost, Host, StringComparison.OrdinalIgnoreCase);
}
