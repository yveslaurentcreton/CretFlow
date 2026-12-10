using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests;

// The ReconfiguredSecretIntention migration (S-043), on a database from before it with a pending re-authorization that
// carries a copy of the secret, as such an authorization was stored then: the migration applies, and the authorization
// keeps the meaning it had when it started, so it completes with its copy even though the secret was replaced since.
public sealed class ReconfiguredSecretIntentionUpgradeTests : IDisposable
{
    private const string AttentionItemsMigration = "20261209233634_AttentionItems";
    private const string Label = "Contoso";
    private const string CopiedExpiry = "2027-06-30";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_PendingReauthorizationWithACopyOfTheSecret_MigratesAndCompletesWithItsCopy()
    {
        // Arrange
        var (connectionId, authorizationId, query, cookies) = await CreateDatabaseWithACopiedSecretAsync();
        using var application = Application();
        using var browser = new Browser(application);
        browser.Cookies.Add(cookies);

        // Act
        (await OAuthFlow.CallbackAsync(browser, query)).Dispose();

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.False(SqliteFile.HasColumn(backup, "PendingAuthorizations", "ReconfiguredSecretIntention"));
        Assert.True(SqliteFile.HasColumn(_directory.DatabasePath, "PendingAuthorizations", "ReconfiguredSecretIntention"));
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, authorizationId)).GetProperty("status").GetString());
        Assert.Equal(OAuthFlow.ClientSecret, _tokenEndpoint.Requests.Last(request => request.GrantType == "authorization_code").Form["client_secret"]);
        var stored = ConnectionSeed.StoredValues(_directory, Label).ClientSecret;
        Assert.Equal(OAuthFlow.ClientSecret, ConnectionSeed.Unprotect(application, CredentialKind.ClientSecret, stored!));
        Assert.Equal(CopiedExpiry, (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("secretExpiresOn").GetString());
    }

    // The current build connects a Web connection, starts a re-authorization that keeps the secret and replaces the
    // secret; the database then goes back down to the AttentionItems migration, and the pending authorization gets the
    // copy of the secret and its expiry date that the build of that migration stored when it started.
    private async Task<(Guid ConnectionId, Guid AuthorizationId, string Query, CookieCollection Cookies)> CreateDatabaseWithACopiedSecretAsync()
    {
        Guid connectionId;
        BrowserAuthorization started;
        string code;
        string copiedSecret;
        CookieCollection cookies;
        using (var application = Application())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint, Label);
            (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
            copiedSecret = ConnectionSeed.StoredValues(_directory, Label).ClientSecret!;
            started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
            code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
            Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = "synthetic-client-secret-7", secretExpiresOn = "2028-01-31" }));
            cookies = browser.Cookies.GetAllCookies();
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(AttentionItemsMigration, TestContext.Current.CancellationToken);
        }

        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "PendingAuthorizations", "ReconfiguredSecretIntention"));
        SqliteFile.Execute(
            _directory.DatabasePath,
            $"UPDATE PendingAuthorizations SET ReconfiguredClientSecret = '{copiedSecret}', ReconfiguredSecretExpiresOn = '{CopiedExpiry}' WHERE Id = '{started.AuthorizationId.ToString().ToUpperInvariant()}'");
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations WHERE ReconfiguredClientSecret IS NOT NULL"));
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }

        return (connectionId, started.AuthorizationId, OAuthFlow.Query(code, started.State), cookies);
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(_tokenEndpoint);
}
