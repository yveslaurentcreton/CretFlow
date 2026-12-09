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

    // Each backup waits for a write committed after the previous one, so the writer is busy across all of them.
    [Fact]
    public async Task BackUp_WhileAnotherConnectionWrites_GivesAConsistentCopy()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var backup = application.Services.GetRequiredService<DatabaseBackup>();
        SqliteFile.Execute(_directory.DatabasePath, "CREATE TABLE Item (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Padding BLOB NOT NULL)");
        using var stopWriting = new CancellationTokenSource();
        using var committed = new SemaphoreSlim(0);
        var writes = Task.Run(() => WriteUntilStopped(committed, stopWriting.Token), TestContext.Current.CancellationToken);

        // Act
        var backups = new List<DatabaseBackupFile>();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(
                await committed.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken),
                $"Waited {Eventually.Timeout.TotalSeconds:0} seconds for a write before backup {i + 1}, in vain.");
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

        using var application = new CretFlowApplication(_directory).WithTimeProvider(time).WithoutHostedService<DailyBackupService>();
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
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time).WithoutHostedService<DailyBackupService>();
        var backup = application.Services.GetRequiredService<DatabaseBackup>();
        backup.BackUpDailyIfDue();
        time.Advance(TimeSpan.FromHours(23));

        // Act
        var taken = backup.BackUpDailyIfDue();

        // Assert
        Assert.Null(taken);
        Assert.Single(_directory.Backups("daily"));
    }

    // The check timer exists once the start has completed. The clock first moves to just before the hourly check and
    // the test waits for the lease renewal on the way, so the lease is still held when the check finds a backup due.
    [Fact]
    public async Task DailyBackupService_AnHourAfterTheStart_TakesTheDueDailyBackup()
    {
        // Arrange
        var start = new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(start);
        Directory.CreateDirectory(_directory.BackupsDirectory);
        var previous = new DatabaseBackupFile(BackupKind.Daily, start.UtcDateTime.AddHours(-23)).FileName;
        File.WriteAllBytes(Path.Combine(_directory.BackupsDirectory, previous), []);
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time);
        application.Start();
        time.Advance(TimeSpan.FromMinutes(59.5));
        var renewedUntil = start.UtcDateTime.AddMinutes(59.5) + InstanceLeaseHolder.Duration;
        await Eventually.WaitUntilAsync(
            $"the lease renewed until {renewedUntil:O}",
            () => (string?)SqliteFile.Scalar(_directory.DatabasePath, "SELECT ExpiresAtUtc FROM InstanceLease") == $"{renewedUntil:yyyy-MM-dd HH:mm:ss}");

        // Act
        time.Advance(TimeSpan.FromSeconds(30));

        // Assert
        var due = new DatabaseBackupFile(BackupKind.Daily, start.UtcDateTime.AddHours(1)).FileName;
        await Eventually.WaitUntilAsync($"the daily backup {due}", () => _directory.Backups("daily").Select(Path.GetFileName).Contains(due));
        Assert.Equal([previous, due], _directory.Backups("daily").Select(Path.GetFileName));
    }

    private long WriteUntilStopped(SemaphoreSlim committed, CancellationToken cancellationToken)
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
            committed.Release();
            Thread.Sleep(1);
        }

        return written;
    }

    private sealed record BackupBody(string FileName, DateTime CreatedAt);
}
