using System.Net;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests;

// A database from the milestone's first build, before the owner account existed.
public sealed class OwnerAccountUpgradeTests : IDisposable
{
    private const string InitialMigration = "20261209100701_Initial";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseAtTheInitialMigration_BacksUpFirstThenAddsTheOwnerAccount()
    {
        // Arrange
        await CreateDatabaseAtTheInitialMigrationAsync();
        using var application = new CretFlowApplication(_directory);

        // Act
        using var browser = await Browser.WithOwnerAsync(application);

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
        Assert.Equal(InitialMigration, SqliteFile.Scalar(backup, """SELECT group_concat(MigrationId) FROM "__EFMigrationsHistory" """));
        Assert.False(SqliteFile.HasTable(backup, "AspNetUsers"));
        Assert.True(SqliteFile.HasTable(_directory.DatabasePath, "AspNetUsers"));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM InstanceLease"));
    }

    [Fact]
    public async Task Start_RestoredPreMigrationBackup_UpgradesItAgainAndRuns()
    {
        // Arrange
        await CreateDatabaseAtTheInitialMigrationAsync();
        using (var upgraded = new CretFlowApplication(_directory))
        {
            using var browser = await Browser.WithOwnerAsync(upgraded);
        }

        var backup = Assert.Single(_directory.Backups("pre-migration"));
        RestoreDatabaseFrom(backup);
        using var restored = new CretFlowApplication(_directory);

        // Act
        using var client = restored.CreateClient();
        using var ready = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);
        using var visitor = new Browser(restored);
        var setup = await visitor.StatusAsync(HttpMethod.Get, "/api/setup");

        // Assert
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, setup);
        Assert.Equal(2, _directory.Backups("pre-migration").Count);
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AspNetUsers"));
    }

    private async Task CreateDatabaseAtTheInitialMigrationAsync()
    {
        Directory.CreateDirectory(_directory.DataDirectory);
        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using var context = new CretFlowDbContext(options);
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", TestContext.Current.CancellationToken);
        await context.GetService<IMigrator>().MigrateAsync(InitialMigration, TestContext.Current.CancellationToken);
    }

    // As the documentation describes it: with CretFlow stopped, the backup takes the place of the database.
    private void RestoreDatabaseFrom(string backup)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(_directory.DataDirectory, "cretflow.db*"))
        {
            File.Delete(file);
        }

        File.Copy(backup, _directory.DatabasePath);
    }
}
