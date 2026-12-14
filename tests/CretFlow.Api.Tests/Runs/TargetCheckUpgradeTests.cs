using CretFlow.Api.Data;
using CretFlow.Api.Tests.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests.Runs;

// The TargetCheck migration (S-048), on a database at the schema of main before it (the RunItemBeforeKept migration): a
// run item recorded before it has no note, and no generation of a removed mirror is known yet.
public sealed class TargetCheckUpgradeTests : IDisposable
{
    private const string RunItemBeforeKeptMigration = "20261213145123_RunItemBeforeKept";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseWithARunItemAtTheRunItemBeforeKeptMigration_BacksUpFirstThenAddsTheNoteAsNoneAndAnEmptyRemovedMirrors()
    {
        // Arrange
        await CreateDatabaseWithARunItemAtTheRunItemBeforeKeptMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        await browser.SignInAsync();

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal(RunItemBeforeKeptMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.False(SqliteFile.HasColumn(backup, "RunItems", "Note"));
        Assert.True(SqliteFile.HasColumn(_directory.DatabasePath, "RunItems", "Note"));
        Assert.True(SqliteFile.HasColumn(_directory.DatabasePath, "RemovedMirrors", "RemovedAt"));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM RunItems WHERE Note IS NULL AND Action = 'Updated'"));
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM RemovedMirrors"));
        var run = await HistoryApi.GetAsync(browser, "/api/runs/00000000-0000-0000-0000-000000000001");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, run.GetProperty("items")[0].GetProperty("note").ValueKind);
    }

    // The current build creates the owner and a flow; the database then goes back down to the RunItemBeforeKept
    // migration and gets a run with one item.
    private async Task CreateDatabaseWithARunItemAtTheRunItemBeforeKeptMigrationAsync()
    {
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            await FlowSeed.MirrorAsync(application);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(RunItemBeforeKeptMigration, TestContext.Current.CancellationToken);
        }

        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "RunItems", "Note"));
        var flowId = SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM Flows");
        SqliteFile.Execute(_directory.DatabasePath, $"""
            INSERT INTO Runs (Id, FlowId, FlowName, FlowVersion, Reason, StartedAt, Read, Created, Updated, Removed, Retired, Recreated, Skipped, Failed)
            VALUES ('00000000-0000-0000-0000-000000000001', '{flowId}', 'Contoso mirror', 1, 'Schedule', '2026-12-10 09:00:00', 1, 0, 1, 0, 0, 0, 0, 0);
            INSERT INTO RunItems (Id, RunId, Position, RecordedAt, Action, NodeId, SourceKeyHash)
            VALUES ('00000000-0000-0000-0000-000000000002', '00000000-0000-0000-0000-000000000001', 0, '2026-12-10 09:00:01', 'Updated', 'target', 'hash');
            """);
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }
    }
}
