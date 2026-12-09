using System.Net;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests;

// The AttentionItems migration, on a database from before it with a connection in each state: a connection that
// already needs re-authorization gets its one open item, the others none, and the migration changes no connection. The
// one set aside for missing keys is connected again by the start's check, since its keys are there, which resolves it.
public sealed class AttentionItemsUpgradeTests : IDisposable
{
    private const string OAuthClientMigration = "20261209192926_OAuthClient";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseAtTheOAuthClientMigration_BacksUpFirstThenRaisesOneItemPerConnectionThatNeedsReauthorization()
    {
        // Arrange
        var (pendingId, authorizationId) = await CreateDatabaseAtTheOAuthClientMigrationAsync();
        var connectionsBefore = ConnectionRows();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        var signIn = await browser.SignInAsync();
        var items = await AttentionTests.ItemsAsync(browser);
        var resolved = await AttentionTests.ItemsAsync(browser, "resolved");
        using var outcome = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{pendingId}/authorization/{authorizationId}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signIn);
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal(OAuthClientMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.False(SqliteFile.HasTable(backup, "AttentionItems"));
        var connectionsAfter = ConnectionRows();
        Assert.Equal(connectionsBefore.Where(row => row.Label != "Northwind Traders"), connectionsAfter.Where(row => row.Label != "Northwind Traders"));
        Assert.Equal(("Connected", null), connectionsAfter.Single(row => row.Label == "Northwind Traders") is var northwind ? (northwind.State, northwind.Reason) : default);
        var open = Assert.Single(items);
        Assert.Equal(("Fabrikam", "grantRejected", "synthetic-provider-code"), Describe(open));
        Assert.Equal(("Northwind Traders", "keysMissing", "synthetic-provider-code"), Describe(Assert.Single(resolved)));
        Assert.All(items.Concat(resolved), item =>
        {
            Assert.Equal("connection.reauthorizationRequired", item.GetProperty("kind").GetString());
            Assert.Equal("reauthorize", item.GetProperty("action").GetProperty("kind").GetString());
            Assert.Equal(item.GetProperty("subject").GetProperty("id").GetGuid(), item.GetProperty("id").GetGuid());
        });
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations WHERE ProviderErrorStage IS NULL"));
    }

    private static (string? Label, string? Reason, string? ProviderCode) Describe(System.Text.Json.JsonElement item) => (
        item.GetProperty("subject").GetProperty("label").GetString(),
        item.GetProperty("details").GetProperty("reason").GetString(),
        item.GetProperty("details").GetProperty("providerCode").GetString());

    private List<(string Label, string State, string? Reason, string? RefreshToken, long Version)> ConnectionRows()
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Label, State, Reason, RefreshToken, Version FROM Connections ORDER BY Label";
        using var reader = command.ExecuteReader();
        var rows = new List<(string, string, string?, string?, long)>();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt64(4)));
        }

        return rows;
    }

    // The current build creates the owner and four connections, one in each state (a pending one with a pending
    // authorization, a connected one, one whose grant was rejected and one whose keys are missing); the database then
    // goes back down to the OAuthClient migration.
    private async Task<(Guid PendingId, Guid AuthorizationId)> CreateDatabaseAtTheOAuthClientMigrationAsync()
    {
        Guid pendingId;
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            pendingId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.Google("Fabrikam Google"));
            await ConnectionEndpointsTests.AddCalendarAndPendingAuthorizationAsync(application, pendingId);
            await ConnectionSeed.ConnectedAsync(application, "Contoso", "synthetic-refresh-token-1", "synthetic-client-secret-1");
            await ConnectionSeed.ConnectedAsync(application, "Fabrikam", "synthetic-refresh-token-2", "synthetic-client-secret-2", ReauthorizationReason.GrantRejected);
            await ConnectionSeed.ConnectedAsync(application, "Northwind Traders", "synthetic-refresh-token-3", clientSecret: null, ReauthorizationReason.KeysMissing);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using var context = new CretFlowDbContext(options);
        await context.GetService<IMigrator>().MigrateAsync(OAuthClientMigration, TestContext.Current.CancellationToken);
        Assert.False(SqliteFile.HasTable(_directory.DatabasePath, "AttentionItems"));
        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "PendingAuthorizations", "ProviderErrorStage"));
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }

        var authorizationId = Guid.Parse((string)SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM PendingAuthorizations")!);
        return (pendingId, authorizationId);
    }
}
