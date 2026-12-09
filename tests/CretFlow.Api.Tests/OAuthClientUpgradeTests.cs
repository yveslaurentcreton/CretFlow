using System.Net;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests;

// The OAuthClient migration, on a database from before it that holds a pending authorization.
public sealed class OAuthClientUpgradeTests : IDisposable
{
    private const string ConnectionsMigration = "20261209181304_Connections";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseAtTheConnectionsMigration_BacksUpFirstThenKeepsThePendingAuthorization()
    {
        // Arrange
        var (connectionId, authorizationId) = await CreateDatabaseAtTheConnectionsMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        var signIn = await browser.SignInAsync();
        using var outcome = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}/authorization/{authorizationId}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signIn);
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal(ConnectionsMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations WHERE FailureReason IS NULL AND ProviderErrorCodes = ''"));
    }

    // The current build creates the owner, a Google connection and a pending authorization; the database then goes back
    // down to the Connections migration.
    private async Task<(Guid ConnectionId, Guid AuthorizationId)> CreateDatabaseAtTheConnectionsMigrationAsync()
    {
        Guid connectionId;
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            connectionId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.Google("Northwind Traders"));
            await ConnectionEndpointsTests.AddCalendarAndPendingAuthorizationAsync(application, connectionId);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using var context = new CretFlowDbContext(options);
        await context.GetService<IMigrator>().MigrateAsync(ConnectionsMigration, TestContext.Current.CancellationToken);
        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "PendingAuthorizations", "FailureReason"));
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }

        var authorizationId = Guid.Parse((string)SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM PendingAuthorizations")!);
        return (connectionId, authorizationId);
    }
}
