using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests.Flows;

// The FlowEnabledAt migration (S-039), on a database at the schema of main before it: an active or paused flow counts
// as enabled at its last run, or at its creation when it never ran; a disabled flow has no time until it is enabled.
public sealed class FlowEnabledAtUpgradeTests : IDisposable
{
    private const string PreviousMigration = "20261213145123_RunItemBeforeKept";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseWithFlowsBeforeTheMigration_BacksUpFirstThenSetsEnabledAtOfEnabledFlows()
    {
        // Arrange
        await CreateDatabaseBeforeTheMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        await browser.SignInAsync();

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal(PreviousMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.False(SqliteFile.HasColumn(backup, "Flows", "EnabledAt"));
        Assert.Equal("2026-12-11 08:00:00", SqliteFile.Scalar(_directory.DatabasePath, "SELECT EnabledAt FROM Flows WHERE Name = 'Ran'"));
        Assert.Equal("2026-12-10 09:00:00", SqliteFile.Scalar(_directory.DatabasePath, "SELECT EnabledAt FROM Flows WHERE Name = 'Never ran'"));
        Assert.Equal(DBNull.Value, SqliteFile.Scalar(_directory.DatabasePath, "SELECT EnabledAt FROM Flows WHERE Name = 'Disabled'"));
    }

    // The current build creates the owner and a flow; the database then goes back down to the migration before and gets
    // three flows: one active that ran, one paused that never ran, and one disabled.
    private async Task CreateDatabaseBeforeTheMigrationAsync()
    {
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            await FlowSeed.MirrorAsync(application);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(PreviousMigration, TestContext.Current.CancellationToken);
        }

        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "Flows", "EnabledAt"));
        SqliteFile.Execute(_directory.DatabasePath, """
            UPDATE Flows SET Name = 'Ran', State = 'Active', CreatedAt = '2026-12-10 09:00:00', LastRunAt = '2026-12-11 08:00:00';
            INSERT INTO Flows (Id, Version, Name, State, PauseReason, PausedAt, DefinitionJson, DefinitionVersion, DefinitionSavedAt, GuardWaivedForNextRun, MarkerGeneration, CreatedAt)
            SELECT '00000000-0000-0000-0000-000000000011', 1, 'Never ran', 'Paused', 'GoogleQuota', '2026-12-10 10:00:00', DefinitionJson, 1, CreatedAt, 0, 0, '2026-12-10 09:00:00' FROM Flows WHERE Name = 'Ran';
            INSERT INTO Flows (Id, Version, Name, State, DefinitionJson, DefinitionVersion, DefinitionSavedAt, GuardWaivedForNextRun, MarkerGeneration, CreatedAt)
            SELECT '00000000-0000-0000-0000-000000000012', 1, 'Disabled', 'Disabled', DefinitionJson, 1, CreatedAt, 0, 0, '2026-12-10 09:00:00' FROM Flows WHERE Name = 'Ran';
            """);
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }
    }
}
