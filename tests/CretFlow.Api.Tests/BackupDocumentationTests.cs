using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using CretFlow.Api.Data;
using Microsoft.Extensions.Configuration;

namespace CretFlow.Api.Tests;

// The documentation and the Settings page say how backups are named, where they are kept, how often they are written
// and how many are kept (REQ-064). These tests compare each statement with the product, so that changing one without
// the other fails.
public sealed partial class BackupDocumentationTests
{
    private static readonly string[] Numbers = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    public static TheoryData<string> Kinds { get; } = new() { nameof(BackupKind.PreMigration), nameof(BackupKind.Daily), nameof(BackupKind.Manual) };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void BackupPage_FileNameOfTheKind_IsTheOneTheProductWrites(string kindName)
    {
        // Arrange: the page's own example of <time> is a moment as the product writes it.
        var kind = Enum.Parse<BackupKind>(kindName);
        var page = Page("backup-and-restore.md");
        var example = ExampleTime().Match(page);
        Assert.True(example.Success, "The page gives no example of <time>.");
        var moment = DatabaseBackupFile.Parse($"cretflow-daily-{example.Groups["time"].Value}.db", BackupKind.Daily);
        Assert.NotNull(moment);

        // Act
        var written = new DatabaseBackupFile(kind, moment.CreatedAtUtc).FileName;

        // Assert
        Assert.Contains($"`{written.Replace(example.Groups["time"].Value, "<time>", StringComparison.Ordinal)}`", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Documentation_EveryBackupFileItNames_HasANameTheProductWrites()
    {
        // Arrange
        var pages = Directory.GetFiles(Path.Combine(RepositoryRoot().FullName, "docs"), "*.md");

        // Act
        var named = pages
            .SelectMany(page => BackupFileName().Matches(File.ReadAllText(page)).Select(match => (Page: Path.GetFileName(page), Name: match.Value, Kind: match.Groups["kind"].Value)))
            .ToList();

        // Assert
        Assert.Contains(named, file => file.Page == "backup-and-restore.md");
        Assert.All(named, file => Assert.True(DatabaseBackupFile.Parse(file.Name, KindNamed(file.Kind)) is not null, $"{file.Page} names {file.Name}, which is not a name the product writes."));
    }

    [Fact]
    public void BackupPage_NumbersOfBackupsKept_AreTheProducts()
    {
        // Act
        var page = Page("backup-and-restore.md");

        // Assert
        Assert.Contains($"it keeps the {Numbers[DatabaseBackup.DailyBackupsKept]} newest daily backups and removes older ones", page, StringComparison.Ordinal);
        Assert.Contains($"it keeps the {Numbers[DatabaseBackup.ManualBackupsKept]} newest of these and removes older ones", page, StringComparison.Ordinal);
        Assert.Contains($"CretFlow keeps the {Numbers[DatabaseBackup.ManualBackupsKept]} newest backups made this way", page, StringComparison.Ordinal);
    }

    // What CretFlow keeps: how long a backup keeps the subjects and locations it holds, by kind.
    [Fact]
    public void MirrorPage_HowLongABackupKeepsWhatItHolds_IsTheProducts()
    {
        // Act
        var page = Page("mirror.md");

        // Assert: a daily backup a day apart from the next, the seven newest kept.
        Assert.Equal(TimeSpan.FromDays(1), DatabaseBackup.DailyInterval);
        Assert.Contains($"a daily backup after {Numbers[DatabaseBackup.DailyBackupsKept]} days;", page, StringComparison.Ordinal);
        Assert.Contains($"a backup made with **Back up now** once you have made {Numbers[DatabaseBackup.ManualBackupsKept]} newer ones that way, which may be never;", page, StringComparison.Ordinal);
        Assert.Contains("a backup from before a schema upgrade, or a copy you made elsewhere, only when you remove it.", page, StringComparison.Ordinal);
    }

    [Fact]
    public void BackupPage_DirectoryAndSchedule_AreTheProducts()
    {
        // Act
        var page = Page("backup-and-restore.md");

        // Assert
        Assert.Contains($"writes backups of its database into `{DefaultBackupsDirectory()}`", page, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromDays(1), DatabaseBackup.DailyInterval);
        Assert.Contains("once a day while it runs", page, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromHours(1), DailyBackupService.CheckInterval);
        Assert.Contains("It checks every hour, so on a new installation the first daily backup is written within an hour after you create the owner account", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_ScreenSectionAndAction_AreNamedAsOnTheScreen()
    {
        // Arrange
        var messages = Messages();
        var (settings, backups, backUpNow) = (messages["nav.settings"], messages["settings.backups.title"], messages["settings.backups.action"]);

        // Act
        var backupPage = Page("backup-and-restore.md");
        var installation = Page("installation.md");
        var upgrade = Page("upgrade.md");
        var configuration = Page("configuration.md");
        var mirror = Page("mirror.md");

        // Assert
        Assert.Contains($"On the **{settings}** page, under **{backups}**, choose **{backUpNow}**.", backupPage, StringComparison.Ordinal);
        Assert.Contains($"when you choose **{backUpNow}** (", backupPage, StringComparison.Ordinal);
        Assert.Contains($"choose **{backUpNow}** under **{backups}** on the **{settings}** page", installation, StringComparison.Ordinal);
        Assert.Contains($"Choose **{backUpNow}** under **{backups}** on the **{settings}** page", upgrade, StringComparison.Ordinal);
        Assert.Contains($"The **{settings}** page shows the version, and under **{backups}** it writes a backup of the database when you choose **{backUpNow}**", configuration, StringComparison.Ordinal);
        Assert.Contains($"a backup made with **{backUpNow}**", mirror, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsPage_WhatItSaysAboutBackups_IsWhatTheProductDoesAndTheDocumentationSays()
    {
        // Arrange
        var page = Page("backup-and-restore.md");

        // Act
        var messages = Messages();

        // Assert
        Assert.Equal(DefaultBackupsDirectory(), messages["settings.backups.directory"]);
        Assert.Equal(Path.GetFileName(new DataOptions().BackupsDirectory()), messages["settings.backups.name"]);
        Assert.Equal(DataDirectoryVariable(), messages["settings.backups.variable"]);
        Assert.Contains($"CretFlow keeps the {Numbers[DatabaseBackup.ManualBackupsKept]} newest backups made here and removes older ones.", messages["settings.backups.when"], StringComparison.Ordinal);
        Assert.Contains("once a day", messages["settings.backups.intro"], StringComparison.Ordinal);
        Assert.StartsWith($"# {messages["settings.backups.guide"]} ", page, StringComparison.Ordinal);
    }

    // A page of the documentation as one line: its text is wrapped, and a statement may stand across two lines.
    private static string Page(string name) =>
        Whitespace().Replace(File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", name)), " ");

    // The texts of the screens, from the frontend's message catalogue.
    private static Dictionary<string, string> Messages()
    {
        var catalogue = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "src", "CretFlow.Web", "src", "messages", "en.json"));
        return JsonSerializer.Deserialize<Dictionary<string, string>>(catalogue)!;
    }

    // The backups directory under the default data directory, as the container has it.
    private static string DefaultBackupsDirectory()
    {
        var options = new DataOptions();
        return $"{options.DataDirectory}/{Path.GetFileName(options.BackupsDirectory())}";
    }

    // The variable that names the data directory, as the options class binds it.
    private static string DataDirectoryVariable() =>
        typeof(DataOptions).GetProperty(nameof(DataOptions.DataDirectory))!.GetCustomAttribute<ConfigurationKeyNameAttribute>()!.Name;

    private static BackupKind KindNamed(string name) => name switch
    {
        "pre-migration" => BackupKind.PreMigration,
        "daily" => BackupKind.Daily,
        "manual" => BackupKind.Manual,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a kind of backup."),
    };

    [GeneratedRegex(@"`<time>` is the moment of the backup in UTC, for example `(?<time>[^`]+)`")]
    private static partial Regex ExampleTime();

    [GeneratedRegex(@"cretflow-(?<kind>pre-migration|daily|manual)-[0-9A-Za-z]+\.db")]
    private static partial Regex BackupFileName();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CretFlow.slnx")))
            {
                return directory;
            }
        }

        throw new InvalidOperationException($"No CretFlow.slnx found above {AppContext.BaseDirectory}.");
    }
}
