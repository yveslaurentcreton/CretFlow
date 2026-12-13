using CretFlow.Api.Data;
using CretFlow.Api.Tests.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests.Runs;

// The RunItemBeforeKept migration, on a database at the schema of main before it (the RunRecords migration): a changed
// field recorded before it counts as kept.
public sealed class RunItemBeforeKeptUpgradeTests : IDisposable
{
    private const string RunRecordsMigration = "20261210183828_RunRecords";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseWithAChangedFieldAtTheRunRecordsMigration_BacksUpFirstThenAddsBeforeKeptAsKept()
    {
        // Arrange
        await CreateDatabaseWithAChangedFieldAtTheRunRecordsMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        await browser.SignInAsync();

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal(RunRecordsMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.False(SqliteFile.HasColumn(backup, "RunItemFields", "BeforeKept"));
        Assert.True(SqliteFile.HasColumn(_directory.DatabasePath, "RunItemFields", "BeforeKept"));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM RunItemFields WHERE BeforeKept = 1 AND Before = 'before' AND After = 'after'"));
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM RunItemFields WHERE BeforeKept <> 1"));
    }

    // The current build creates the owner and a flow; the database then goes back down to the RunRecords migration and
    // gets a run with one item and one changed field.
    private async Task CreateDatabaseWithAChangedFieldAtTheRunRecordsMigrationAsync()
    {
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            await FlowSeed.MirrorAsync(application);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(RunRecordsMigration, TestContext.Current.CancellationToken);
        }

        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "RunItemFields", "BeforeKept"));
        var flowId = SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM Flows");
        SqliteFile.Execute(_directory.DatabasePath, $"""
            INSERT INTO Runs (Id, FlowId, FlowName, FlowVersion, Reason, StartedAt, Read, Created, Updated, Removed, Retired, Recreated, Skipped, Failed)
            VALUES ('00000000-0000-0000-0000-000000000001', '{flowId}', 'Contoso mirror', 1, 'Schedule', '2026-12-10 09:00:00', 1, 0, 1, 0, 0, 0, 0, 0);
            INSERT INTO RunItems (Id, RunId, Position, RecordedAt, Action, NodeId, SourceKeyHash)
            VALUES ('00000000-0000-0000-0000-000000000002', '00000000-0000-0000-0000-000000000001', 0, '2026-12-10 09:00:01', 'Updated', 'target', 'hash');
            INSERT INTO RunItemFields (RunItemId, Field, Before, After)
            VALUES ('00000000-0000-0000-0000-000000000002', 'Location', 'before', 'after');
            """);
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }
    }
}
