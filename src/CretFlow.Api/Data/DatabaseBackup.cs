using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Data;

internal sealed partial class DatabaseBackup(
    IOptions<DataOptions> options,
    TimeProvider timeProvider,
    ILogger<DatabaseBackup> logger)
{
    // The newest backups kept of each kind that CretFlow removes by itself. A backup from before a migration is never
    // removed. docs/backup-and-restore.md and the Settings page state both numbers; BackupDocumentationTests compares.
    public const int DailyBackupsKept = 7;
    public const int ManualBackupsKept = 7;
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
            try
            {
                WriteOnlineBackup(partialPath);
                File.Move(partialPath, path);
            }
            catch
            {
                // A backup that fails leaves nothing behind: on a disk that is full, its unfinished file would stay
                // in the way of the next one.
                DeleteUnfinished(partialPath);
                throw;
            }

            LogBackupWritten(_logger, backup.FileName);
            return backup;
        }
    }

    public DatabaseBackupFile? BackUpDailyIfDue()
    {
        lock (_gate)
        {
            var newest = Backups(BackupKind.Daily).FirstOrDefault();
            var isDue = newest is null || _timeProvider.GetUtcNow().UtcDateTime - newest.CreatedAtUtc >= DailyInterval;
            if (!isDue)
            {
                return null;
            }

            var backup = BackUp(BackupKind.Daily);
            RemoveOlderBackups(backup, DailyBackupsKept);
            return backup;
        }
    }

    // A backup made on demand, from the Settings page. Only the newest of that kind are kept, so that the action
    // cannot fill the disk; daily backups and backups from before a migration are not touched by it.
    public DatabaseBackupFile BackUpOnDemand()
    {
        lock (_gate)
        {
            var backup = BackUp(BackupKind.Manual);
            RemoveOlderBackups(backup, ManualBackupsKept);
            return backup;
        }
    }

    // SQLite's online backup API copies a consistent snapshot while other connections keep writing;
    // a file copy of a database in WAL mode is not consistent.
    private void WriteOnlineBackup(string targetPath)
    {
        var targetConnectionString = new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false }.ToString();
        using var source = DatabaseConnection.Open(_options.Value.ConnectionString());
        using var target = DatabaseConnection.Open(targetConnectionString);
        source.BackupDatabase(target);

        // A rollback journal keeps the backup in one self-contained file, which is what a restore copies.
        using var command = target.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = DELETE;";
        command.ExecuteNonQuery();
    }

    // Keeps the backup just written and the newest others of its kind, `kept` in all, and removes the rest. The backup
    // just written always stays, also when a clock that was set back gives it a name earlier than the others. It is
    // told from the others by its file name: a name holds the moment to the millisecond, the clock counts finer, so a
    // backup read back from its name never equals the one just written. A file that cannot be deleted does not undo the
    // backup: it is logged, and tried again after the next backup of its kind.
    private void RemoveOlderBackups(DatabaseBackupFile written, int kept)
    {
        foreach (var backup in Backups(written.Kind).Where(other => other.FileName != written.FileName).Skip(kept - 1))
        {
            try
            {
                File.Delete(Path.Combine(_options.Value.BackupsDirectory(), backup.FileName));
                LogBackupRemoved(_logger, backup.FileName);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogBackupNotRemoved(_logger, backup.FileName, exception);
            }
        }
    }

    // The backups of a kind that CretFlow named itself, newest first. A file with another name is not listed, so a copy
    // that someone put beside them is never counted or removed.
    private List<DatabaseBackupFile> Backups(BackupKind kind)
    {
        if (!Directory.Exists(_options.Value.BackupsDirectory()))
        {
            return [];
        }

        return Directory.EnumerateFiles(_options.Value.BackupsDirectory(), DatabaseBackupFile.SearchPattern(kind))
            .Select(path => DatabaseBackupFile.Parse(Path.GetFileName(path), kind))
            .OfType<DatabaseBackupFile>()
            .OrderByDescending(backup => backup.CreatedAtUtc)
            .ToList();
    }

    private static void DeleteUnfinished(string partialPath)
    {
        try
        {
            File.Delete(partialPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The failure of the backup itself is what the caller reports.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database backup {FileName} written")]
    private static partial void LogBackupWritten(ILogger logger, string fileName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database backup {FileName} removed")]
    private static partial void LogBackupRemoved(ILogger logger, string fileName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database backup {FileName} could not be removed; the next backup of its kind tries again")]
    private static partial void LogBackupNotRemoved(ILogger logger, string fileName, Exception exception);
}
