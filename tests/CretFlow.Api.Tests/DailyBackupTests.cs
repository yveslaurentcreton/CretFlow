using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The daily backup waits for the owner (S-003): a backup from before the owner exists restores to the first-start
// screen, and as the newest daily backup it would keep the first one that holds the owner a day away.
//
// Moving the fake clock fires every timer of the application for the time passed, the scheduler's every 5 seconds
// among them. A test that calls the check itself therefore runs without the periodic services, and a test of the
// hosted service keeps only the lease and the daily backup.
public sealed class DailyBackupTests : IDisposable
{
    private const int Days = 3;

    private static readonly DateTimeOffset Start = new(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Hour = DailyBackupService.CheckInterval;

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _time = new(Start);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_NoOwnerAndAnOlderSchema_WritesTheBackupBeforeTheMigrationButNoDailyBackup()
    {
        // Arrange
        await CreateDatabaseAtItsFirstMigrationAsync();
        using var application = WithTheHostedDailyBackup();

        // Act
        application.Start();
        await TheCheckAtTheStartFoundNoOwnerAsync(application);

        // Assert
        Assert.Single(_directory.Backups("pre-migration"));
        Assert.Empty(_directory.Backups("daily"));
    }

    [Fact]
    public async Task BackUpDaily_NoOwnerAtTheStartAndAtEveryHourlyCheckOfThreeDays_WritesNoDailyBackup()
    {
        // Arrange
        using var application = WithTheCheckCalledByTheTest();
        var check = application.Services.GetRequiredService<BackUpDaily>();

        // Act
        var written = new List<DatabaseBackupFile?> { await check.ExecuteAsync(TestContext.Current.CancellationToken) };
        for (var hour = 1; hour <= Days * 24; hour++)
        {
            _time.Advance(Hour);
            written.Add(await check.ExecuteAsync(TestContext.Current.CancellationToken));
        }

        // Assert
        Assert.All(written, Assert.Null);
        Assert.Empty(_directory.Backups("daily"));
    }

    // The check timer exists once the start has completed. The clock first moves to just before the hourly check and
    // the test waits for the lease renewal on the way, so the lease is still held when the check runs.
    [Fact]
    public async Task DailyBackupService_OwnerCreatedAfterTheStart_TheNextHourlyCheckWritesADailyBackupThatHoldsTheOwner()
    {
        // Arrange
        using var application = WithTheHostedDailyBackup();
        application.Start();
        await TheCheckAtTheStartFoundNoOwnerAsync(application);
        using var browser = await Browser.WithOwnerAsync(application);
        var nothingBeforeTheHourlyCheck = _directory.Backups("daily");

        // Act
        _time.Advance(TimeSpan.FromMinutes(59.5));
        var renewedUntil = Start.UtcDateTime.AddMinutes(59.5) + InstanceLeaseHolder.Duration;
        await Eventually.WaitUntilAsync(
            $"the lease renewed until {renewedUntil:O}",
            () => (string?)SqliteFile.Scalar(_directory.DatabasePath, "SELECT ExpiresAtUtc FROM InstanceLease") == $"{renewedUntil:yyyy-MM-dd HH:mm:ss}");
        _time.Advance(TimeSpan.FromSeconds(30));

        // Assert
        var due = DailyBackupAt(Start + Hour);
        await Eventually.WaitUntilAsync($"the daily backup {due}", () => DailyBackups().Contains(due));
        Assert.Empty(nothingBeforeTheHourlyCheck);
        Assert.Equal([due], DailyBackups());
        AssertHoldsTheOwner(due);
    }

    // Only the instance that holds the instance lease writes daily backups (REQ-044): a second container on the same
    // data writes none, also when the owner exists and one is due. Its first check after it took the lease writes one,
    // which shows that its checks ran; the check of the start ran before it, without the lease.
    [Fact]
    public async Task DailyBackupService_AnotherInstanceHoldsTheLease_WritesNoDailyBackupUntilThisOneHoldsIt()
    {
        // Arrange: the owner exists, no daily backup does, and another instance holds the lease for a year yet.
        using (var earlier = WithTheCheckCalledByTheTest())
        {
            (await Browser.WithOwnerAsync(earlier)).Dispose();
        }

        SqliteFile.Execute(_directory.DatabasePath, $"UPDATE InstanceLease SET Holder = 'another-instance', ExpiresAtUtc = '{Start.UtcDateTime.AddYears(1):yyyy-MM-dd HH:mm:ss}'");
        using var application = WithTheHostedDailyBackup();
        application.Start();
        var lease = application.Services.GetRequiredService<InstanceLeaseHolder>();

        // Act: the other instance stops and releases the lease, and this one takes it at its next attempt.
        SqliteFile.Execute(_directory.DatabasePath, $"UPDATE InstanceLease SET Holder = '', ExpiresAtUtc = '{DateTime.UnixEpoch:yyyy-MM-dd HH:mm:ss}'");
        _time.Advance(InstanceLeaseHolder.RenewalInterval);
        await Eventually.WaitUntilAsync("this instance to take the lease", () => lease.IsHeld);
        var takenAt = _time.GetUtcNow().UtcDateTime;
        _time.Advance(TimeSpan.FromMinutes(59));
        var renewedUntil = Start.UtcDateTime.AddMinutes(59.5) + InstanceLeaseHolder.Duration;
        await Eventually.WaitUntilAsync(
            $"the lease renewed until {renewedUntil:O}",
            () => (string?)SqliteFile.Scalar(_directory.DatabasePath, "SELECT ExpiresAtUtc FROM InstanceLease") == $"{renewedUntil:yyyy-MM-dd HH:mm:ss}");
        _time.Advance(TimeSpan.FromSeconds(30));
        await Eventually.WaitUntilAsync("a daily backup", () => DailyBackups().Count > 0);

        // Assert: the one daily backup was written while this instance held the lease.
        var written = DatabaseBackupFile.Parse(Assert.Single(DailyBackups()), BackupKind.Daily);
        Assert.NotNull(written);
        Assert.True(written.CreatedAtUtc >= takenAt, $"The daily backup {written.FileName} was written before this instance took the lease at {takenAt:O}.");
        Assert.True(lease.IsHeld);
    }

    [Fact]
    public async Task BackUpDaily_OwnerExists_WritesOneBackupADayAndKeepsTheSevenNewest()
    {
        // Arrange
        const int days = 9;
        using var application = WithTheCheckCalledByTheTest();
        using var browser = await Browser.WithOwnerAsync(application);
        var check = application.Services.GetRequiredService<BackUpDaily>();

        // Act: the check of the start, then every hourly check of nine days.
        var written = new List<string>();
        for (var hour = 0; hour <= days * 24; hour++)
        {
            if (hour > 0)
            {
                _time.Advance(Hour);
            }

            if (await check.ExecuteAsync(TestContext.Current.CancellationToken) is { } backup)
            {
                written.Add(backup.FileName);
            }
        }

        // Assert: one at the start, since none existed, and one each time the newest is a day old.
        var onePerDay = Enumerable.Range(0, days + 1).Select(day => DailyBackupAt(Start.AddDays(day))).ToList();
        Assert.Equal(onePerDay, written);
        Assert.Equal(onePerDay[^DatabaseBackup.DailyBackupsKept..], DailyBackups());
        AssertHoldsTheOwner(onePerDay[^1]);
    }

    // Every instance of 0.1.0 wrote a daily backup at its first start, before it had an owner.
    [Fact]
    public async Task BackUpDaily_DailyBackupFromBeforeTheOwnerAndNoOwnerForDays_WritesNoFurtherOneUntilTheFirstCheckWithTheOwner()
    {
        // Arrange
        using var application = WithTheCheckCalledByTheTest();
        var beforeTheOwner = WriteADailyBackupWithoutAskingForTheOwner(application);
        var check = application.Services.GetRequiredService<BackUpDaily>();
        var withoutOwner = new List<DatabaseBackupFile?>();
        for (var hour = 1; hour <= Days * 24; hour++)
        {
            _time.Advance(Hour);
            withoutOwner.Add(await check.ExecuteAsync(TestContext.Current.CancellationToken));
        }

        var keptWithoutOwner = DailyBackups();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        _time.Advance(Hour);
        var withOwner = await check.ExecuteAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.All(withoutOwner, Assert.Null);
        Assert.Equal([beforeTheOwner], keptWithoutOwner);
        var first = DailyBackupAt(Start.AddHours((Days * 24) + 1));
        Assert.Equal(first, withOwner?.FileName);
        Assert.Equal([beforeTheOwner, first], DailyBackups());
        AssertHoldsTheOwner(first);
    }

    [Fact]
    public async Task BackUpDaily_OwnerCreatedWithinADayOfTheBackupFromBeforeTheOwner_WritesTheNextOneWhenThatBackupIsADayOld()
    {
        // Arrange
        using var application = WithTheCheckCalledByTheTest();
        var beforeTheOwner = WriteADailyBackupWithoutAskingForTheOwner(application);
        var check = application.Services.GetRequiredService<BackUpDaily>();
        _time.Advance(2 * Hour);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act: the hourly checks from the third hour to the twenty-fourth.
        var written = new Dictionary<int, string?>();
        for (var hour = 3; hour <= 24; hour++)
        {
            _time.Advance(Hour);
            written[hour] = (await check.ExecuteAsync(TestContext.Current.CancellationToken))?.FileName;
        }

        // Assert
        var aDayLater = DailyBackupAt(Start.AddDays(1));
        Assert.All(written.Where(hourly => hourly.Key < 24), hourly => Assert.Null(hourly.Value));
        Assert.Equal(aDayLater, written[24]);
        Assert.Equal([beforeTheOwner, aDayLater], DailyBackups());
        AssertHoldsTheOwner(aDayLater);
    }

    private CretFlowApplication WithTheHostedDailyBackup() =>
        new CretFlowApplication(_directory).WithTimeProvider(_time).WithoutPeriodicServices(typeof(InstanceLeaseService), typeof(DailyBackupService));

    private CretFlowApplication WithTheCheckCalledByTheTest() =>
        new CretFlowApplication(_directory).WithTimeProvider(_time).WithoutPeriodicServices();

    // The check of the start runs on a thread of its own after the start has completed. Only once it has said that it
    // found no owner is it known to have run, and to have run before the test creates the owner.
    private static Task TheCheckAtTheStartFoundNoOwnerAsync(CretFlowApplication application) =>
        Eventually.WaitUntilAsync(
            "the check at the start to say that no daily backup is written without an owner",
            () => application.Logs.Entries.Any(entry => entry.Category == typeof(BackUpDaily).FullName && entry.Message.StartsWith("No daily database backup is written while CretFlow has no owner", StringComparison.Ordinal)));

    // What 0.1.0 did at every check: a daily backup when none is younger than a day, whether or not an owner exists.
    private static string WriteADailyBackupWithoutAskingForTheOwner(CretFlowApplication application)
    {
        var backup = application.Services.GetRequiredService<DatabaseBackup>().BackUpDailyIfDue();
        Assert.NotNull(backup);
        return backup.FileName;
    }

    private List<string> DailyBackups() => _directory.Backups("daily").Select(path => Path.GetFileName(path)).ToList();

    private static string DailyBackupAt(DateTimeOffset moment) => new DatabaseBackupFile(BackupKind.Daily, moment.UtcDateTime).FileName;

    private void AssertHoldsTheOwner(string fileName)
    {
        var path = Path.Combine(_directory.BackupsDirectory, fileName);
        Assert.Equal("ok", SqliteFile.Scalar(path, "PRAGMA integrity_check"));
        Assert.Equal(Browser.OwnerUserName, SqliteFile.Scalar(path, "SELECT group_concat(UserName) FROM AspNetUsers"));
    }

    // A database of the first build: the start finds migrations to apply and backs it up first.
    private async Task CreateDatabaseAtItsFirstMigrationAsync()
    {
        Directory.CreateDirectory(_directory.DataDirectory);
        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using var context = new CretFlowDbContext(options);
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", TestContext.Current.CancellationToken);
        await context.GetService<IMigrator>().MigrateAsync(context.Database.GetMigrations().First(), TestContext.Current.CancellationToken);
    }
}
