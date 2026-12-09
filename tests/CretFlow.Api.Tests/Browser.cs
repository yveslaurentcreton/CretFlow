using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;

namespace CretFlow.Api.Tests;

// A browser on the API in memory: it keeps its cookies and, like the frontend, sends the anti-forgery token from
// the XSRF-TOKEN cookie with every state-changing request.
internal sealed class Browser : IDisposable
{
    public const string OwnerDisplayName = "Alex Example";
    public const string OwnerUserName = "alex@example.com";
    public const string OwnerPassword = "example-password-1";

    private readonly CretFlowApplication _application;
    private readonly Uri _baseAddress;

    // An observer, such as a ResponseCapture, sees every request and response of this browser.
    public Browser(CretFlowApplication application, Uri? baseAddress = null, DelegatingHandler? observer = null)
    {
        _application = application;
        _baseAddress = baseAddress ?? new Uri("https://localhost/");
        DelegatingHandler[] handlers = observer is null
            ? [new AntiforgeryHeader(this), new CookieContainerHandler(Cookies)]
            : [observer, new AntiforgeryHeader(this), new CookieContainerHandler(Cookies)];
        Client = application.CreateDefaultClient(_baseAddress, handlers);
    }

    public CookieContainer Cookies { get; } = new();

    public HttpClient Client { get; }

    public bool SendsAntiforgeryToken { get; set; } = true;

    public static async Task<Browser> WithOwnerAsync(CretFlowApplication application, DelegatingHandler? observer = null)
    {
        var browser = new Browser(application, observer: observer);
        var status = await browser.SetUpOwnerAsync();
        Assert.Equal(HttpStatusCode.NoContent, status);
        return browser;
    }

    public void Dispose() => Client.Dispose();

    public string? Cookie(string name) => Cookies.GetCookies(_baseAddress)[name]?.Value;

    // As the owner does: with the setup code that the log of this start announced.
    public async Task<HttpStatusCode> SetUpOwnerAsync(string userName = OwnerUserName, string password = OwnerPassword)
    {
        await StatusAsync(HttpMethod.Get, "/api/setup");
        var status = await StatusAsync(HttpMethod.Post, "/api/setup", new { setupCode = _application.AnnouncedSetupCode(), displayName = OwnerDisplayName, userName, password });
        await StatusAsync(HttpMethod.Get, "/api/session");
        return status;
    }

    public async Task<HttpStatusCode> SignInAsync(string userName = OwnerUserName, string password = OwnerPassword, bool keepSignedIn = true)
    {
        using var response = await SignInResponseAsync(userName, password, keepSignedIn);
        await StatusAsync(HttpMethod.Get, "/api/session");
        return response.StatusCode;
    }

    public async Task<HttpResponseMessage> SignInResponseAsync(string userName = OwnerUserName, string password = OwnerPassword, bool keepSignedIn = true)
    {
        // As the frontend does: the session check renews the token for the identity the browser has now.
        await StatusAsync(HttpMethod.Get, "/api/session");
        return await SendAsync(HttpMethod.Post, "/api/session", new { userName, password, keepSignedIn });
    }

    public async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path, object? body = null)
    {
        using var response = await SendAsync(method, path, body);
        return response.StatusCode;
    }

    // A cancellation token other than the test's lets a test leave a request in flight, as a browser that closes does.
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, CancellationToken? cancellationToken = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await Client.SendAsync(request, cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private sealed class AntiforgeryHeader(Browser browser) : DelegatingHandler
    {
        private readonly Browser _browser = browser;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isSafe = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head;
            if (!isSafe && _browser.SendsAntiforgeryToken && _browser.Cookie("XSRF-TOKEN") is { } token)
            {
                request.Headers.Add("X-XSRF-TOKEN", token);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
