using System.Diagnostics;
using System.Globalization;

namespace CretFlow.Api.Data;

internal sealed record DatabaseBackupFile(BackupKind Kind, DateTime CreatedAtUtc)
{
    private const string Prefix = "cretflow-";
    private const string Extension = ".db";
    private const string TimestampFormat = "yyyyMMdd'T'HHmmssfff'Z'";

    public string FileName => $"{Prefix}{KindName(Kind)}-{CreatedAtUtc.ToString(TimestampFormat, CultureInfo.InvariantCulture)}{Extension}";

    public static string SearchPattern(BackupKind kind) => $"{Prefix}{KindName(kind)}-*{Extension}";

    public static DatabaseBackupFile? Parse(string fileName, BackupKind kind)
    {
        var prefix = $"{Prefix}{KindName(kind)}-";
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal) || !fileName.EndsWith(Extension, StringComparison.Ordinal))
        {
            return null;
        }

        var timestamp = fileName.AsSpan(prefix.Length, fileName.Length - prefix.Length - Extension.Length);
        var parsed = DateTime.TryParseExact(
            timestamp,
            TimestampFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var createdAtUtc);
        return parsed ? new DatabaseBackupFile(kind, createdAtUtc) : null;
    }

    private static string KindName(BackupKind kind) => kind switch
    {
        BackupKind.PreMigration => "pre-migration",
        BackupKind.Daily => "daily",
        BackupKind.Manual => "manual",
        _ => throw new UnreachableException(),
    };
}
