using CretFlow.Api.Data;

namespace CretFlow.Api.Tests;

public sealed class DatabaseStartTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Start_EmptyDataDirectory_CreatesTheDatabaseWithoutPreMigrationBackup()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        application.Start();

        // Assert
        Assert.True(SqliteFile.HasTable(_directory.DatabasePath, "InstanceLease"));
        Assert.Equal("wal", SqliteFile.Scalar(_directory.DatabasePath, "PRAGMA journal_mode"));
        Assert.Empty(_directory.Backups("pre-migration"));
        Assert.True(Directory.Exists(_directory.KeysDirectory));
    }

    [Fact]
    public void Start_PendingMigrations_BacksUpBeforeMigrating()
    {
        // Arrange
        CreateDatabaseOfAnEarlierBuild();
        using var application = new CretFlowApplication(_directory);

        // Act
        application.Start();

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.True(SqliteFile.HasTable(backup, "EarlierBuild"));
        Assert.False(SqliteFile.HasTable(backup, "InstanceLease"));
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
        Assert.True(SqliteFile.HasTable(_directory.DatabasePath, "InstanceLease"));
        Assert.Equal("Contoso", SqliteFile.Scalar(_directory.DatabasePath, "SELECT Value FROM EarlierBuild"));
    }

    [Fact]
    public void Start_MigrateOnStartFalseWithPendingMigrations_StopsAndNamesTheMigrateCommand()
    {
        // Arrange
        CreateDatabaseOfAnEarlierBuild();
        using var application = new CretFlowApplication(_directory).WithSetting("CRETFLOW_MIGRATE_ON_START", "false");

        // Act
        var exception = Assert.IsType<DatabaseStartException>(application.StartFailure());

        // Assert
        Assert.Contains("`migrate`", exception.Message, StringComparison.Ordinal);
        Assert.False(SqliteFile.HasTable(_directory.DatabasePath, "InstanceLease"));
        Assert.Empty(_directory.Backups("pre-migration"));
    }

    [Fact]
    public void Start_AbandonedMigrationLock_StopsAndNamesReleaseLock()
    {
        // Arrange
        StartAndStopOnce();
        SqliteFile.Execute(_directory.DatabasePath, """INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, '2026-12-09 10:00:00+00:00')""");
        using var application = new CretFlowApplication(_directory);

        // Act
        var exception = Assert.IsType<DatabaseStartException>(application.StartFailure());

        // Assert
        Assert.Contains("migrate --release-lock", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_SchemaNewerThanTheApplication_StopsAndNamesTheNewerMigration()
    {
        // Arrange
        StartAndStopOnce();
        SqliteFile.Execute(_directory.DatabasePath, """INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('29991231000000_FromANewerVersion', '10.0.16')""");
        using var application = new CretFlowApplication(_directory);

        // Act
        var exception = Assert.IsType<DatabaseStartException>(application.StartFailure());

        // Assert
        Assert.Contains("29991231000000_FromANewerVersion", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_MigrationFails_StopsAndKeepsTheBackupFromBefore()
    {
        // Arrange
        SqliteFile.Execute(_directory.DatabasePath, "CREATE TABLE InstanceLease (Conflicting TEXT); INSERT INTO InstanceLease VALUES ('Fabrikam');");
        using var application = new CretFlowApplication(_directory);

        // Act
        var exception = Assert.IsType<DatabaseStartException>(application.StartFailure());

        // Assert
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Contains(Path.GetFileName(backup), exception.Message, StringComparison.Ordinal);
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
        Assert.Equal("Fabrikam", SqliteFile.Scalar(backup, "SELECT Conflicting FROM InstanceLease"));
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, """SELECT COUNT(*) FROM "__EFMigrationsHistory" """));
    }

    private void CreateDatabaseOfAnEarlierBuild() =>
        SqliteFile.Execute(_directory.DatabasePath, "PRAGMA journal_mode = WAL; CREATE TABLE EarlierBuild (Value TEXT); INSERT INTO EarlierBuild VALUES ('Contoso');");

    private void StartAndStopOnce()
    {
        using var application = new CretFlowApplication(_directory);
        application.Start();
    }
}
