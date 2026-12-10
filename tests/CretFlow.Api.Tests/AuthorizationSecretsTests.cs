using System.Net;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Codes, verifiers, secrets and tokens never leave (REQ-055): every response of a session through the authorization
// endpoints, the token source, a connection set aside, its attention items, its re-authorization and a secret replaced
// with the refresh that follows it, and every log entry down to Trace, is searched for each value the fake token
// endpoint issued or received.
public sealed class AuthorizationSecretsTests : IDisposable
{
    private const string NewSecret = "synthetic-client-secret-8";
    private const string ReplacementSecret = "synthetic-client-secret-9";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task ResponsesAndLogs_AuthorizationsAndRefreshesWithSyntheticCredentials_ContainNone()
    {
        // Arrange
        var capture = new ResponseCapture();
        using var application = new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock)
            .WithSetting("Logging:LogLevel:Default", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
            .WithSetting("Logging:LogLevel:System.Net.Http", "Trace");
        using var browser = await Browser.WithOwnerAsync(application, capture);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var otherId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint, "Fabrikam", "client-2");

        // Act
        var (completed, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, connectionId, completed.AuthorizationId);
        var replayCode = _tokenEndpoint.SignIn(completed.AuthorizationUrl);
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(replayCode, completed.State))).Dispose();
        var tokens = new List<AccessTokenResult> { await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken) };
        _tokenEndpoint.GrantedScopes = ["openid"];
        _tokenEndpoint.ExpectSecret("client-2", NewSecret);
        var (refused, refusedRedirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, otherId, new { redirectChoice = "public", secret = NewSecret });
        refusedRedirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, otherId, refused.AuthorizationId);
        _tokenEndpoint.GrantedScopes = null;
        var declined = await OAuthFlow.StartAsync(browser, otherId);
        (await OAuthFlow.CallbackAsync(browser, $"error=access_denied&state={declined.State}")).Dispose();
        await OAuthFlow.OutcomeAsync(browser, otherId, declined.AuthorizationId);
        _clock.Advance(TimeSpan.FromHours(1));
        tokens.Add(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        _clock.Advance(TimeSpan.FromHours(1));
        for (var i = 0; i < 4; i++)
        {
            _tokenEndpoint.AnswerNext(HttpStatusCode.ServiceUnavailable);
        }

        tokens.Add(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        tokens.Add(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        await browser.StatusAsync(HttpMethod.Get, "/api/connections");
        await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}");
        await browser.StatusAsync(HttpMethod.Get, "/api/attention?state=open");
        var (reauthorized, reauthorizedRedirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        reauthorizedRedirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, connectionId, reauthorized.AuthorizationId);
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.AnswerNext(HttpStatusCode.Unauthorized, "invalid_client");
        tokens.Add(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var replaced = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = ReplacementSecret });
        await browser.StatusAsync(HttpMethod.Get, "/api/attention?state=open");
        await browser.StatusAsync(HttpMethod.Get, "/api/attention?state=resolved");

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(tokens[0]);
        Assert.IsType<AccessTokenResult.Issued>(tokens[1]);
        Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(tokens[2]);
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(tokens[3]);
        Assert.Equal(ReauthorizationReason.ClientRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(tokens[4]).Reason);
        Assert.Equal(HttpStatusCode.NoContent, replaced);
        Assert.Contains(_tokenEndpoint.Requests, request => request.Form.GetValueOrDefault("client_secret") == ReplacementSecret);
        Assert.Contains(capture.Responses, response => response.Contains("\"kind\":\"connection.reauthorizationRequired\"", StringComparison.Ordinal));
        Assert.Contains(_tokenEndpoint.Requests, request => request.GrantType == "refresh_token");
        string[] forbidden = [.. _tokenEndpoint.IssuedAndReceivedValues, NewSecret, ReplacementSecret, replayCode, .. tokens.OfType<AccessTokenResult.Issued>().Select(token => token.AccessToken)];
        Assert.True(forbidden.Length >= 12, $"Only {forbidden.Length} values were searched for.");
        Assert.Contains(application.Logs.Entries, entry => entry.Category.StartsWith("System.Net.Http.HttpClient", StringComparison.Ordinal));
        // Without the first line of each capture: it quotes the request, whose redirect address carries the code.
        var responses = capture.Responses.Select(response => response[(response.IndexOf('\n', StringComparison.Ordinal) + 1)..]).ToList();
        foreach (var value in forbidden)
        {
            Assert.False(responses.Any(response => response.Contains(value, StringComparison.Ordinal)), $"A response holds forbidden value {Array.IndexOf(forbidden, value)}.");
            var logged = application.Logs.Entries.FirstOrDefault(entry => entry.Message.Contains(value, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(value, StringComparison.Ordinal) == true);
            Assert.True(logged is null, $"A log entry of {logged?.Category} holds forbidden value {Array.IndexOf(forbidden, value)}.");
        }
    }
}
