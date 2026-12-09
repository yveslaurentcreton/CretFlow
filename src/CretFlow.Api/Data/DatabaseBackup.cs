using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Data;

internal sealed partial class DatabaseBackup(
    IOptions<DataOptions> options,
    TimeProvider timeProvider,
    ILogger<DatabaseBackup> logger)
{
    public const int DailyBackupsKept = 7;
    public static readonly TimeSpan DailyInterval = TimeSpan.FromDays(1);

    private readonly IOptions<DataOptions> _options = options;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<DatabaseBackup> _logger = logger;
    private readonly Lock _gate = new();

    public DatabaseBackupFile BackUp(BackupKind kind)
    {
        lock (_gate)
        {
            var backup = new DatabaseBackupFile(kind, _timeProvider.GetUtcNow().UtcDateTime);
            Directory.CreateDirectory(_options.Value.BackupsDirectory());
            var path = Path.Combine(_options.Value.BackupsDirectory(), backup.FileName);
            var partialPath = path + ".partial";
            File.Delete(partialPath);
            WriteOnlineBackup(partialPath);
            File.Move(partialPath, path);
            LogBackupWritten(_logger, backup.FileName);
            return backup;
        }
    }

    public DatabaseBackupFile? BackUpDailyIfDue()
    {
        lock (_gate)
        {
            var newest = DailyBackups().FirstOrDefault();
            var isDue = newest is null || _timeProvider.GetUtcNow().UtcDateTime - newest.CreatedAtUtc >= DailyInterval;
            if (!isDue)
            {
                return null;
            }

            var backup = BackUp(BackupKind.Daily);
            RemoveOldDailyBackups();
            return backup;
        }
    }

    // SQLite's online backup API copies a consistent snapshot while other connections keep writing;
    // a file copy of a database in WAL mode is not consistent.
    private void WriteOnlineBackup(string targetPath)
    {
        var targetConnectionString = new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false }.ToString();
        using var source = new SqliteConnection(_options.Value.ConnectionString());
        using var target = new SqliteConnection(targetConnectionString);
        source.Open();
        target.Open();
        source.BackupDatabase(target);

        // A rollback journal keeps the backup in one self-contained file, which is what a restore copies.
        using var command = target.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = DELETE;";
        command.ExecuteNonQuery();
    }

    private void RemoveOldDailyBackups()
    {
        foreach (var backup in DailyBackups().Skip(DailyBackupsKept))
        {
            File.Delete(Path.Combine(_options.Value.BackupsDirectory(), backup.FileName));
            LogBackupRemoved(_logger, backup.FileName);
        }
    }

    private List<DatabaseBackupFile> DailyBackups()
    {
        if (!Directory.Exists(_options.Value.BackupsDirectory()))
        {
            return [];
        }

        return Directory.EnumerateFiles(_options.Value.BackupsDirectory(), DatabaseBackupFile.SearchPattern(BackupKind.Daily))
            .Select(path => DatabaseBackupFile.Parse(Path.GetFileName(path), BackupKind.Daily))
            .OfType<DatabaseBackupFile>()
            .OrderByDescending(backup => backup.CreatedAtUtc)
            .ToList();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database backup {FileName} written")]
    private static partial void LogBackupWritten(ILogger logger, string fileName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Daily database backup {FileName} removed")]
    private static partial void LogBackupRemoved(ILogger logger, string fileName);
}
