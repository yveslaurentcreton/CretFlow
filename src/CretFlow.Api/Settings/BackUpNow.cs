using CretFlow.Api.Data;
using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Settings;

// "Back up now" on the Settings page: one backup of the database, written while CretFlow keeps running.
internal sealed partial class BackUpNow(DatabaseBackup backup, ILogger<BackUpNow> logger)
{
    private readonly DatabaseBackup _backup = backup;
    private readonly ILogger<BackUpNow> _logger = logger;

    // Null when the backup could not be written; the log then says why.
    public DatabaseBackupFile? Execute()
    {
        try
        {
            return _backup.BackUpOnDemand();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            LogBackupFailed(_logger, exception);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The database backup on demand failed")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception);
}
