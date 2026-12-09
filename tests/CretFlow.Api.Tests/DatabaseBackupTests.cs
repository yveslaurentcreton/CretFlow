using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using CretFlow.Api.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

public sealed class DatabaseBackupTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task BackUp_WhileAnotherConnectionWrites_GivesAConsistentCopy()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var backup = application.Services.GetRequiredService<DatabaseBackup>();
        SqliteFile.Execute(_directory.DatabasePath, "CREATE TABLE Item (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Padding BLOB NOT NULL)");
        using var stopWriting = new CancellationTokenSource();
        var writes = Task.Run(() => WriteUntilStopped(stopWriting.Token), TestContext.Current.CancellationToken);

        // Act
        var backups = new List<DatabaseBackupFile>();
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            backups.Add(backup.BackUp(BackupKind.Manual));
        }

        await stopWriting.CancelAsync();
        var written = await writes;

        // Assert
        Assert.True(written > 0);
        foreach (var file in backups)
        {
            var path = Path.Combine(_directory.BackupsDirectory, file.FileName);
            Assert.Equal("ok", SqliteFile.Scalar(path, "PRAGMA integrity_check"));
            Assert.Equal("delete", SqliteFile.Scalar(path, "PRAGMA journal_mode"));
            Assert.Equal(1L, SqliteFile.Scalar(path, "SELECT COUNT(*) FROM InstanceLease"));
            var rows = Convert.ToInt64(SqliteFile.Scalar(path, "SELECT COUNT(*) FROM Item"), CultureInfo.InvariantCulture);
            var maxId = Convert.ToInt64(SqliteFile.Scalar(path, "SELECT COALESCE(MAX(Id), 0) FROM Item"), CultureInfo.InvariantCulture);
            Assert.Equal(maxId, rows);
        }

        Assert.Equal(written, Convert.ToInt64(SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Item"), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task PostBackups_Running_WritesAManualBackup()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.PostAsync(new Uri("/api/settings/backups", UriKind.Relative), null, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<BackupBody>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        var backup = Assert.Single(_directory.Backups("manual"));
        Assert.Equal(Path.GetFileName(backup), body.FileName);
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
    }

    [Fact]
    public void BackUpDailyIfDue_SevenEarlierDailyBackups_RemovesTheOldestAndKeepsSeven()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        Directory.CreateDirectory(_directory.BackupsDirectory);
        var earlier = Enumerable.Range(1, 7)
            .Select(day => new DatabaseBackupFile(BackupKind.Daily, now.UtcDateTime.AddDays(-day)).FileName)
            .ToList();
        foreach (var fileName in earlier)
        {
            File.WriteAllBytes(Path.Combine(_directory.BackupsDirectory, fileName), []);
        }

        using var application = new CretFlowApplication(_directory).WithTimeProvider(time);
        var backup = application.Services.GetRequiredService<DatabaseBackup>();

        // Act
        backup.BackUpDailyIfDue();

        // Assert
        var kept = _directory.Backups("daily").Select(Path.GetFileName).ToList();
        Assert.Equal(DatabaseBackup.DailyBackupsKept, kept.Count);
        Assert.DoesNotContain(earlier[^1], kept);
        Assert.Contains(new DatabaseBackupFile(BackupKind.Daily, now.UtcDateTime).FileName, kept);
    }

    [Fact]
    public void BackUpDailyIfDue_DailyBackupWithinADay_TakesNone()
    {
        // Arrange
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero));
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time);
        var backup = application.Services.GetRequiredService<DatabaseBackup>();
        backup.BackUpDailyIfDue();
        time.Advance(TimeSpan.FromHours(23));

        // Act
        var taken = backup.BackUpDailyIfDue();

        // Assert
        Assert.Null(taken);
        Assert.Single(_directory.Backups("daily"));
    }

    private long WriteUntilStopped(CancellationToken cancellationToken)
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        var written = 0L;
        while (!cancellationToken.IsCancellationRequested)
        {
            using var transaction = connection.BeginTransaction();
            for (var i = 0; i < 20; i++)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO Item (Name, Padding) VALUES ('Northwind Traders', zeroblob(2048))";
                command.ExecuteNonQuery();
                written++;
            }

            transaction.Commit();
            Thread.Sleep(1);
        }

        return written;
    }

    private sealed record BackupBody(string FileName, DateTime CreatedAt);
}
