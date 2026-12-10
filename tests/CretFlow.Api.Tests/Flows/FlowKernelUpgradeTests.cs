using System.Net;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CretFlow.Api.Tests.Flows;

// The FlowKernel migration, on a new database and on one at the last migration of M-002.
public sealed class FlowKernelUpgradeTests : IDisposable
{
    private const string LastMigrationOfM002 = "20261210004144_ReconfiguredSecretIntention";

    private static readonly string[] FlowTables = ["Flows", "FlowVersions", "FlowDefaults"];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_EmptyDataDirectory_CreatesTheFlowTablesWithTheDefaultsRow()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = await Browser.WithOwnerAsync(application);

        // Assert
        Assert.All(FlowTables, table => Assert.True(SqliteFile.HasTable(_directory.DatabasePath, table), $"{table} is missing."));
        AssertDefaultsRow(_directory.DatabasePath);
    }

    [Fact]
    public async Task Start_DatabaseWithAConnectionAtTheLastMigrationOfM002_BacksUpFirstThenAddsTheFlowTablesAndTheDefaults()
    {
        // Arrange
        await CreateDatabaseWithAConnectionAtTheLastMigrationOfM002Async();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();

        // Act
        using var browser = new Browser(application);
        var signIn = await browser.SignInAsync();

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signIn);
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
        Assert.Equal(LastMigrationOfM002, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.All(FlowTables, table => Assert.False(SqliteFile.HasTable(backup, table), $"The backup has {table}."));
        Assert.All(FlowTables, table => Assert.True(SqliteFile.HasTable(_directory.DatabasePath, table), $"{table} is missing."));
        AssertDefaultsRow(_directory.DatabasePath);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Connections"));
    }

    // The defaults of REQ-015, REQ-028, REQ-059 and REQ-078, in one row.
    private static void AssertDefaultsRow(string databasePath)
    {
        using var connection = SqliteFile.Open(databasePath);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, DaysBack, DaysAhead, IntervalMinutes, DetailLevel, UnansweredMark, TentativeMark, DeclinedMark, MirrorDeclined,
                PrivateAppointments, Reminders, GuardMinimum, GuardPercent, MarkerEnabled, MarkerDelayMinutes, TitleRetentionDays
            FROM FlowDefaults
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        var row = string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(index => Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("1|7|120|2|TitleTimeLocation|[?]|[~]|[x]|0|Mask|None|20|25|1|30|30", row);
        Assert.False(reader.Read());
    }

    // The current build creates the owner and a connection; the database then goes back down to M-002's last migration.
    private async Task CreateDatabaseWithAConnectionAtTheLastMigrationOfM002Async()
    {
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            using var browser = await Browser.WithOwnerAsync(application);
            await FlowSeed.Microsoft365Async(application, "Contoso", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(LastMigrationOfM002, TestContext.Current.CancellationToken);
        }

        Assert.All(FlowTables, table => Assert.False(SqliteFile.HasTable(_directory.DatabasePath, table)));
        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }
    }
}
