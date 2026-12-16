using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

public sealed class DatabaseBackupTests : IDisposable
{
    private const string BackupsPath = "/api/settings/backups";

    // A file name holds the moment of its backup to the millisecond; the real clock counts in ticks of 100 nanoseconds.
    private const long TicksBelowAMillisecond = 4321;

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);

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
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/settings/backups");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<BackupBody>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        var backup = Assert.Single(_directory.Backups("manual"));
        Assert.Equal(Path.GetFileName(backup), body.FileName);
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
    }

    // The action on the Settings page must not fill the disk: of the backups made on demand the seven newest are kept.
    // Eight of each other kind stay as they are, also beyond their own seven, and so does a file CretFlow did not name.
    // The real clock counts finer than the millisecond a file name holds, so the test also runs with such a moment.
    [Theory]
    [InlineData(0)]
    [InlineData(TicksBelowAMillisecond)]
    public async Task PostBackups_NinthBackupOnDemand_KeepsTheSevenNewestOfThatKindAndTouchesNothingElse(long ticks)
    {
        // Arrange
        var now = Now.AddTicks(ticks);
        var onDemand = WriteEarlierBackups(BackupKind.Manual, TimeSpan.FromMinutes(10));
        var daily = WriteEarlierBackups(BackupKind.Daily, TimeSpan.FromDays(1));
        var beforeMigrations = WriteEarlierBackups(BackupKind.PreMigration, TimeSpan.FromDays(30));
        var ownCopy = Path.Combine(_directory.BackupsDirectory, "cretflow-manual-before-the-upgrade.db");
        File.WriteAllBytes(ownCopy, []);
        using var application = new CretFlowApplication(_directory).WithTimeProvider(new FakeTimeProvider(now)).WithoutPeriodicServices();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, BackupsPath);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var ninth = new DatabaseBackupFile(BackupKind.Manual, now.UtcDateTime).FileName;
        List<string> sevenNewest = [.. onDemand[^(DatabaseBackup.ManualBackupsKept - 1)..], ninth];
        Assert.Equal(7, sevenNewest.Count);
        Assert.Equal([.. sevenNewest, Path.GetFileName(ownCopy)], BackupNames("manual"));
        Assert.Equal(daily, BackupNames("daily"));
        Assert.Equal(beforeMigrations, BackupNames("pre-migration"));
    }

    // A clock that was set back gives the new backup a name earlier than the seven that exist. The backup that the
    // answer names stays all the same, and the count stays at seven.
    [Theory]
    [InlineData(0)]
    [InlineData(TicksBelowAMillisecond)]
    public async Task PostBackups_SevenBackupsNamedLaterThanNow_KeepsTheOneJustWritten(long ticks)
    {
        // Arrange
        var now = Now.AddTicks(ticks);
        Directory.CreateDirectory(_directory.BackupsDirectory);
        var namedLater = Enumerable.Range(1, DatabaseBackup.ManualBackupsKept)
            .Select(hours => new DatabaseBackupFile(BackupKind.Manual, now.UtcDateTime.AddHours(hours)).FileName)
            .ToList();
        foreach (var name in namedLater)
        {
            File.WriteAllBytes(Path.Combine(_directory.BackupsDirectory, name), []);
        }

        using var application = new CretFlowApplication(_directory).WithTimeProvider(new FakeTimeProvider(now)).WithoutPeriodicServices();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, BackupsPath);

        // Assert
        var body = await response.Content.ReadFromJsonAsync<BackupBody>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal(new DatabaseBackupFile(BackupKind.Manual, now.UtcDateTime).FileName, body.FileName);
        Assert.Equal(now.UtcDateTime, body.CreatedAt);
        Assert.Equal([body.FileName, .. namedLater[1..]], BackupNames("manual"));
    }

    [Fact]
    public async Task PostBackups_NoSession_IsRefusedAndWritesNoBackup()
    {
        // Arrange: the owner exists, and a visitor holds a token of their own but no session.
        using var application = new CretFlowApplication(_directory).WithoutPeriodicServices();
        (await Browser.WithOwnerAsync(application)).Dispose();
        using var visitor = new Browser(application);
        await visitor.StatusAsync(HttpMethod.Get, "/api/session");
        Assert.NotNull(visitor.Cookie("XSRF-TOKEN"));

        // Act
        using var response = await visitor.SendAsync(HttpMethod.Post, BackupsPath);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Empty(_directory.Backups("manual"));
    }

    [Fact]
    public async Task PostBackups_NoAntiforgeryToken_IsRefusedAndWritesNoBackup()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithoutPeriodicServices();
        using var browser = await Browser.WithOwnerAsync(application);
        browser.SendsAntiforgeryToken = false;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, BackupsPath);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Empty(_directory.Backups("manual"));
    }

    // The settings group reads at most FlowRoutes.MaximumRequestBodySize bytes of a body, as the flows group does. The
    // backup takes no body at all, so a body that announces more is refused before anything is written.
    [Fact]
    public async Task PostBackups_BodyLargerThanTheLimit_IsRefusedWith413AndWritesNoBackup()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithoutPeriodicServices();
        using var browser = await Browser.WithOwnerAsync(application);
        var body = JsonSerializer.Serialize(new { padding = new string('x', (int)FlowRoutes.MaximumRequestBodySize + 1) });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(BackupsPath, UriKind.Relative))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };

        // Act
        using var response = await browser.Client.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(request.Content.Headers.ContentLength > FlowRoutes.MaximumRequestBodySize);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_directory.Backups("manual"));
    }

    // A directory stands where the backup's file must come, so the finished copy cannot take its name.
    [Fact]
    public async Task PostBackups_BackupCannotBeWritten_SaysSoLogsWhyAndLeavesNoUnfinishedFile()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithTimeProvider(new FakeTimeProvider(Now)).WithoutPeriodicServices();
        using var browser = await Browser.WithOwnerAsync(application);
        Directory.CreateDirectory(PathOfTheBackupOnDemandAt(Now));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, BackupsPath);

        // Assert: the answer says that it failed and nothing of why, which the log holds and which names paths of the
        // machine.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var problem = JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal("The backup could not be written.", problem.GetProperty("title").GetString());
        Assert.Equal(["status", "title", "type"], problem.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(_directory.Root, body, StringComparison.Ordinal);
        Assert.DoesNotContain("cretflow-manual-", body, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory.BackupsDirectory));
        // Which of the two the move throws for a directory in its way depends on the operating system.
        Assert.Single(application.Logs.Entries, entry => entry.Level == LogLevel.Error && entry.Exception is IOException or UnauthorizedAccessException && entry.Message == "The database backup on demand failed");
    }

    [Fact]
    public async Task PostBackups_AfterABackupThatCouldNotBeWritten_WritesTheNextOne()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithTimeProvider(new FakeTimeProvider(Now)).WithoutPeriodicServices();
        using var browser = await Browser.WithOwnerAsync(application);
        Directory.CreateDirectory(PathOfTheBackupOnDemandAt(Now));
        Assert.Equal(HttpStatusCode.InternalServerError, await browser.StatusAsync(HttpMethod.Post, BackupsPath));
        Directory.Delete(PathOfTheBackupOnDemandAt(Now));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, BackupsPath);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var backup = Assert.Single(_directory.Backups("manual"));
        Assert.Equal(PathOfTheBackupOnDemandAt(Now), backup);
        Assert.Equal("ok", SqliteFile.Scalar(backup, "PRAGMA integrity_check"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(TicksBelowAMillisecond)]
    public void BackUpDailyIfDue_SevenEarlierDailyBackups_RemovesTheOldestAndKeepsSeven(long ticks)
    {
        // Arrange
        var now = Now.AddTicks(ticks);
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
        var time = new FakeTimeProvider(Now);
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time).WithoutPeriodicServices();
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
    public async Task DailyBackupService_OwnerExistsAnHourAfterTheStart_TakesTheDueDailyBackup()
    {
        // Arrange
        var start = Now;
        var time = new FakeTimeProvider(start);
        Directory.CreateDirectory(_directory.BackupsDirectory);
        var previous = new DatabaseBackupFile(BackupKind.Daily, start.UtcDateTime.AddHours(-23)).FileName;
        File.WriteAllBytes(Path.Combine(_directory.BackupsDirectory, previous), []);
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time);
        using var browser = await Browser.WithOwnerAsync(application);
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

    // Eight empty files of a kind, named as backups made one interval apart before now; their names, oldest first.
    private List<string> WriteEarlierBackups(BackupKind kind, TimeSpan interval)
    {
        Directory.CreateDirectory(_directory.BackupsDirectory);
        var names = Enumerable.Range(1, 8)
            .Select(age => new DatabaseBackupFile(kind, Now.UtcDateTime - (age * interval)).FileName)
            .Reverse()
            .ToList();
        foreach (var name in names)
        {
            File.WriteAllBytes(Path.Combine(_directory.BackupsDirectory, name), []);
        }

        return names;
    }

    private List<string> BackupNames(string kind) => _directory.Backups(kind).Select(path => Path.GetFileName(path)).ToList();

    private string PathOfTheBackupOnDemandAt(DateTimeOffset moment) =>
        Path.Combine(_directory.BackupsDirectory, new DatabaseBackupFile(BackupKind.Manual, moment.UtcDateTime).FileName);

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
