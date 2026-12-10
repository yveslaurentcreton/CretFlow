using CretFlow.Api.Data;
using CretFlow.Api.Tests.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests.Runs;

// The RunRecords migration, on a new database and on one at the schema of main before it (the FlowKernel migration).
public sealed class RunRecordsUpgradeTests : IDisposable
{
    private const string FlowKernelMigration = "20261210044925_FlowKernel";

    private static readonly string[] RunTables = ["Links", "RetryItems", "Runs", "RunNodes", "RunItems", "RunItemFields"];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_EmptyDataDirectory_CreatesTheRunTables()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = await Browser.WithOwnerAsync(application);

        // Assert
        Assert.All(RunTables, table => Assert.True(SqliteFile.HasTable(_directory.DatabasePath, table), $"{table} is missing."));
    }

    [Fact]
    public async Task Start_DatabaseWithAFlowAtTheFlowKernelMigration_BacksUpFirstThenAddsTheRunTablesAndKeepsTheFlow()
    {
        // Arrange
        await CreateDatabaseWithAFlowAtTheFlowKernelMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        await browser.SignInAsync();

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
        Assert.Equal(FlowKernelMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.All(RunTables, table => Assert.False(SqliteFile.HasTable(backup, table), $"The backup has {table}."));
        Assert.All(RunTables, table => Assert.True(SqliteFile.HasTable(_directory.DatabasePath, table), $"{table} is missing."));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Flows"));
        Assert.True(SqliteFile.HasColumn(_directory.DatabasePath, "Links", "Mark"));
        Assert.True(SqliteFile.HasColumn(_directory.DatabasePath, "Runs", "FlowName"));

        // The new tables take rows next to the flow that was there before.
        var flowId = SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM Flows");
        SqliteFile.Execute(_directory.DatabasePath, $"""
            INSERT INTO Links (Id, FlowId, SourceKey, TargetId, Generation, ContentHash, StartUtc, EndUtc, State, Mark, LastSyncAt)
            VALUES ('00000000-0000-0000-0000-000000000001', '{flowId}', 'event-1', 'target-1', 0, 'hash-1', '2026-12-14 10:00:00', '2026-12-14 10:30:00', 'Active', 'None', '2026-12-10 09:00:00')
            """);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Links"));
    }

    // The current build creates the owner and a flow; the database then goes back down to the FlowKernel migration.
    private async Task CreateDatabaseWithAFlowAtTheFlowKernelMigrationAsync()
    {
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            await FlowSeed.MirrorAsync(application);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(FlowKernelMigration, TestContext.Current.CancellationToken);
        }

        Assert.All(RunTables, table => Assert.False(SqliteFile.HasTable(_directory.DatabasePath, table)));
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }
    }
}
