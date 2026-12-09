using System.Net;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests;

// The Connections migration, on a new database and on one from before it.
public sealed class ConnectionsUpgradeTests : IDisposable
{
    private const string OwnerAccountMigration = "20261209130431_OwnerAccount";

    private static readonly string[] ConnectionTables = ["Connections", "ConnectionCalendars", "PendingAuthorizations"];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_EmptyDataDirectory_CreatesTheConnectionTables()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = await Browser.WithOwnerAsync(application);
        await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));

        // Assert
        Assert.All(ConnectionTables, table => Assert.True(SqliteFile.HasTable(_directory.DatabasePath, table), $"{table} is missing."));
        Assert.Empty(_directory.Backups("pre-migration"));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Connections"));
    }

    [Fact]
    public async Task Start_DatabaseWithAnOwnerAtTheOwnerAccountMigration_BacksUpFirstThenAddsTheConnectionTables()
    {
        // Arrange
        await CreateDatabaseWithOwnerAtTheOwnerAccountMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        var signIn = await browser.SignInAsync();
        await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signIn);
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
        Assert.Equal(OwnerAccountMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.All(ConnectionTables, table => Assert.False(SqliteFile.HasTable(backup, table), $"The backup has {table}."));
        Assert.All(ConnectionTables, table => Assert.True(SqliteFile.HasTable(_directory.DatabasePath, table), $"{table} is missing."));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AspNetUsers"));
    }

    // The current build creates the owner; the database then goes back down to the OwnerAccount migration.
    private async Task CreateDatabaseWithOwnerAtTheOwnerAccountMigrationAsync()
    {
        using (var application = new CretFlowApplication(_directory))
        {
            using var browser = await Browser.WithOwnerAsync(application);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using var context = new CretFlowDbContext(options);
        await context.GetService<IMigrator>().MigrateAsync(OwnerAccountMigration, TestContext.Current.CancellationToken);
        Assert.False(SqliteFile.HasTable(_directory.DatabasePath, "Connections"));
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }
    }
}
