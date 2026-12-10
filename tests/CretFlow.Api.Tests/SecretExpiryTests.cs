using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The secret's expiry warning and item (REQ-012) and the secret replacement that gets a connection rejected for its
// client out of ReauthorizationRequired with one refresh at once (S-015).
public sealed class SecretExpiryTests : IDisposable
{
    private const string Label = "Contoso";
    private const string ClientId = "client-of-contoso";
    private const string SeededRefreshToken = "synthetic-refresh-token-seeded";
    private const string SeededSecret = "synthetic-client-secret-6";
    private const string NewSecret = "synthetic-client-secret-7";

    private static readonly DateOnly Today = new(2026, 12, 10);

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => _directory.Dispose();

    // REQ-012, first and second scenarios.
    [Fact]
    public async Task ExpiryIn29Days_WarnsWithOneItem_AndAReplacementWithALaterDateRemovesBothAndIsSentAtTheNextRefresh()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application, Today.AddDays(29));
        _clock.Advance(SecretExpiryCheck.Interval);
        await Eventually.WaitUntilAsync("the hourly check to raise the expiry item", async _ => (await AttentionTests.ItemsAsync(browser)).Count == 1);
        var warned = await ConnectionAsync(browser, connectionId);
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, NewSecret, [SyntheticAuthorizationProfile.RequiredScope]);

        // Act
        var replaced = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = NewSecret, secretExpiresOn = Today.AddMonths(12) });
        var afterwards = await ConnectionAsync(browser, connectionId);
        var open = await AttentionTests.ItemsAsync(browser);
        var resolved = await AttentionTests.ItemsAsync(browser, "resolved");
        var token = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("secretExpiresSoon", warned.GetProperty("warning").GetString());
        Assert.Equal("2027-01-08", warned.GetProperty("secretExpiresOn").GetString());
        Assert.Equal(AttentionKinds.ConnectionSecretExpiresSoon, item.GetProperty("kind").GetString());
        Assert.Equal("secretExpiresSoon", item.GetProperty("details").GetProperty("reason").GetString());
        Assert.Equal("2027-01-08", item.GetProperty("details").GetProperty("secretExpiresOn").GetString());
        Assert.Equal("updateSecret", item.GetProperty("action").GetProperty("kind").GetString());
        Assert.Equal(connectionId, item.GetProperty("action").GetProperty("connectionId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, replaced);
        Assert.Equal(JsonValueKind.Null, afterwards.GetProperty("warning").ValueKind);
        Assert.Equal("2027-12-10", afterwards.GetProperty("secretExpiresOn").GetString());
        Assert.Empty(open);
        Assert.Equal(item.GetProperty("id").GetGuid(), Assert.Single(resolved).GetProperty("id").GetGuid());
        Assert.IsType<AccessTokenResult.Issued>(token);
        Assert.Equal(NewSecret, Assert.Single(_tokenEndpoint.Requests).Form["client_secret"]);
    }

    // REQ-012, third scenario.
    [Fact]
    public async Task NoExpiryDate_HasNoWarningAndAnUnknownExpiry()
    {
        // Arrange
        using var application = Application().WithoutHostedService<SecretExpiryCheck>();
        using var browser = await Browser.WithOwnerAsync(application);
        var withoutDate = await SeedAsync(application, expiresOn: null);
        var publicClient = await ConnectionSeed.ConnectedAsync(application, "Fabrikam", "synthetic-refresh-token-other", clientSecret: null);

        // Act
        await RunCheckAsync(application);
        var connection = await ConnectionAsync(browser, withoutDate);
        var withoutSecret = await ConnectionAsync(browser, publicClient);
        var items = await AttentionTests.ItemsAsync(browser);

        // Assert
        Assert.Equal(JsonValueKind.Null, connection.GetProperty("warning").ValueKind);
        Assert.Equal("unknown", connection.GetProperty("secretExpiry").GetString());
        Assert.Equal(JsonValueKind.Null, withoutSecret.GetProperty("secretExpiry").ValueKind);
        Assert.Empty(items);
    }

    [Fact]
    public async Task ExpiryIn31Days_RaisesNothingUntilTheClockMovesADayAndTheHourlyCheckRuns()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application, Today.AddDays(31));
        await RunCheckAsync(application);
        var before = await ConnectionAsync(browser, connectionId);
        var itemsBefore = await AttentionTests.ItemsAsync(browser);

        // Act
        _clock.Advance(TimeSpan.FromDays(1));
        await Eventually.WaitUntilAsync("the hourly check to raise the expiry item", async _ => (await AttentionTests.ItemsAsync(browser)).Count == 1);
        var after = await ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(JsonValueKind.Null, before.GetProperty("warning").ValueKind);
        Assert.Empty(itemsBefore);
        Assert.Equal("secretExpiresSoon", after.GetProperty("warning").GetString());
    }

    [Fact]
    public async Task ExpiryDatePassed_WarnsThatTheSecretExpired()
    {
        // Arrange
        using var application = Application().WithoutHostedService<SecretExpiryCheck>();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application, Today.AddDays(-1));

        // Act
        await RunCheckAsync(application);
        var connection = await ConnectionAsync(browser, connectionId);
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));

        // Assert
        Assert.Equal("secretExpired", connection.GetProperty("warning").GetString());
        Assert.Equal("secretExpired", item.GetProperty("details").GetProperty("reason").GetString());
    }

    // S-015: the one way out of clientRejected besides a re-authorization.
    [Fact]
    public async Task ReplacingTheSecretOfAClientRejectedConnection_RefreshesAtOnceConnectsAndResolvesTheItem()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application, expiresOn: null);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, NewSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        Assert.Equal(ReauthorizationReason.ClientRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken)).Reason);
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));

        // Act
        var replaced = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = NewSecret });
        var connection = await ConnectionAsync(browser, connectionId);
        var open = await AttentionTests.ItemsAsync(browser);
        var resolved = await AttentionTests.ItemsAsync(browser, "resolved");
        var token = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, replaced);
        Assert.Equal("clientRejected", item.GetProperty("details").GetProperty("reason").GetString());
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, connection.GetProperty("reason").ValueKind);
        Assert.Empty(open);
        Assert.Equal(item.GetProperty("id").GetGuid(), Assert.Single(resolved).GetProperty("id").GetGuid());
        Assert.IsType<AccessTokenResult.Issued>(token);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
        Assert.Equal(NewSecret, _tokenEndpoint.Requests[1].Form["client_secret"]);
    }

    [Fact]
    public async Task ReplacingTheSecretOfAClientRejectedConnectionWithAnotherRejectedOne_KeepsItAsideWithTheNewCode()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application, expiresOn: null);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, NewSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "unauthorized_client");

        // Act
        var replaced = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = "synthetic-client-secret-8" });
        var connection = await ConnectionAsync(browser, connectionId);
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));
        var token = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, replaced);
        Assert.Equal("reauthorizationRequired", connection.GetProperty("state").GetString());
        Assert.Equal("clientRejected", connection.GetProperty("reason").GetString());
        Assert.Equal("unauthorized_client", connection.GetProperty("providerCode").GetString());
        Assert.Equal("unauthorized_client", item.GetProperty("details").GetProperty("providerCode").GetString());
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(token);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task ReplacingTheSecretOfAClientRejectedConnection_TransientAnswer_KeepsItAsItWas()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application, expiresOn: null);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, NewSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var before = await ConnectionAsync(browser, connectionId);
        for (var i = 0; i < 4; i++)
        {
            _tokenEndpoint.AnswerNext(HttpStatusCode.ServiceUnavailable);
        }

        // Act
        var replaced = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = NewSecret });
        var after = await ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, replaced);
        Assert.Equal("reauthorizationRequired", after.GetProperty("state").GetString());
        Assert.Equal("clientRejected", after.GetProperty("reason").GetString());
        Assert.Equal(before.GetProperty("providerCode").GetString(), after.GetProperty("providerCode").GetString());
        Assert.Single(await AttentionTests.ItemsAsync(browser));
    }

    [Theory]
    [InlineData(ReauthorizationReason.GrantRejected)]
    [InlineData(ReauthorizationReason.KeysMissing)]
    [InlineData(ReauthorizationReason.ScopeMissing)]
    [InlineData(ReauthorizationReason.PolicyBlocked)]
    public async Task ReplacingTheSecretOfAConnectionSetAsideForAnotherReason_SendsNothingAndKeepsTheState(ReauthorizationReason reason)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret, reason);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, NewSecret, [SyntheticAuthorizationProfile.RequiredScope]);

        // Act
        var replaced = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = NewSecret });
        var connection = await ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, replaced);
        Assert.Equal("reauthorizationRequired", connection.GetProperty("state").GetString());
        Assert.Equal(ConnectionApiValues.Of(reason), connection.GetProperty("reason").GetString());
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    private static async Task<JsonElement> ConnectionAsync(Browser browser, Guid connectionId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    // A test that needs only the check it runs itself starts the application without the hosted check, which would run
    // the same check at its start, at a moment the test does not choose, and could save the same item first.
    private static async Task RunCheckAsync(CretFlowApplication application)
    {
        await using var scope = application.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CheckSecretExpiry>().ExecuteAsync(TestContext.Current.CancellationToken);
    }

    private static IAccessTokenSource Source(CretFlowApplication application) => application.Services.GetRequiredService<IAccessTokenSource>();

    // The fake knows the refresh token with the seeded secret, unless a test lets it expect another.
    private async Task<Guid> SeedAsync(CretFlowApplication application, DateOnly? expiresOn)
    {
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret, secretExpiresOn: expiresOn);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        return connectionId;
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock);
}
