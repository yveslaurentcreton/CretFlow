using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace CretFlow.Api.Tests;

// The owner's way through an authorization, as the wizard and the browser take it: create a connection, start an
// authorization, sign in at the fake provider and follow the redirect back to CretFlow.
internal static class OAuthFlow
{
    public const string ClientSecret = "synthetic-client-secret-1";

    public static async Task<Guid> CreateConnectionAsync(Browser browser, FakeTokenEndpoint tokenEndpoint, string label = "Contoso", string clientId = "client-1", string secret = ClientSecret)
    {
        tokenEndpoint.ExpectSecret(clientId, secret);
        return await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb(label, clientId, secret));
    }

    public static async Task<BrowserAuthorization> StartAsync(Browser browser, Guid connectionId, object? body = null)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", body ?? new { redirectChoice = "public" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var started = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var authorizationUrl = new Uri(started.GetProperty("authorizationUrl").GetString()!);
        return new BrowserAuthorization(
            started.GetProperty("authorizationId").GetGuid(),
            authorizationUrl,
            QueryHelpers.ParseQuery(authorizationUrl.Query)["state"].ToString(),
            started);
    }

    public static async Task<HttpResponseMessage> CallbackAsync(Browser browser, string query, string path = "/oauth/callback") =>
        await browser.SendAsync(HttpMethod.Get, $"{path}?{query}");

    public static string Query(string code, string state) => $"code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}";

    // Start, sign in and come back: the connection is then authorized, unless the fake refuses.
    public static async Task<(BrowserAuthorization Authorization, HttpResponseMessage Redirect)> AuthorizeAsync(Browser browser, FakeTokenEndpoint tokenEndpoint, Guid connectionId, object? body = null)
    {
        var authorization = await StartAsync(browser, connectionId, body);
        var code = tokenEndpoint.SignIn(authorization.AuthorizationUrl);
        var redirect = await CallbackAsync(browser, Query(code, authorization.State));
        return (authorization, redirect);
    }

    public static async Task<JsonElement> OutcomeAsync(Browser browser, Guid connectionId, Guid authorizationId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}/authorization/{authorizationId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    public static async Task<JsonElement> ConnectionAsync(Browser browser, Guid connectionId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    public static string ConnectionPage(Guid connectionId, Guid authorizationId) =>
        $"{CretFlowApplication.PublicUrl}connections/{connectionId}?authorization={authorizationId}";

    public const string InvalidPage = CretFlowApplication.PublicUrl + "connections?authorization=invalid";
}

internal sealed record BrowserAuthorization(Guid AuthorizationId, Uri AuthorizationUrl, string State, JsonElement Response);
