using CretFlow.Api.Data;

namespace CretFlow.Api.Settings;

internal sealed class BackUpNow(DatabaseBackup backup)
{
    private readonly DatabaseBackup _backup = backup;

    public DatabaseBackupFile Execute() => _backup.BackUp(BackupKind.Manual);
}
