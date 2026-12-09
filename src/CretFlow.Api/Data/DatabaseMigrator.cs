using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Data;

internal sealed partial class DatabaseMigrator(
    IDbContextFactory<CretFlowDbContext> contextFactory,
    DatabaseBackup backup,
    IOptions<DataOptions> options,
    ILogger<DatabaseMigrator> logger)
{
    // EF Core's lock table on SQLite; a crash during a migration leaves its row behind.
    private const string MigrationLockTable = "__EFMigrationsLock";
    private const string CountLockTablesSql =
        "SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = '" + MigrationLockTable + "'";
    private const string CountLockRowsSql = "SELECT COUNT(*) AS \"Value\" FROM \"" + MigrationLockTable + "\"";
    private const string UseWriteAheadLogSql = "PRAGMA journal_mode = WAL;";
    private const string DeleteLockRowsSql = "DELETE FROM \"" + MigrationLockTable + "\"";

    private readonly IDbContextFactory<CretFlowDbContext> _contextFactory = contextFactory;
    private readonly DatabaseBackup _backup = backup;
    private readonly IOptions<DataOptions> _options = options;
    private readonly ILogger<DatabaseMigrator> _logger = logger;

    public async Task<DatabaseState> ReadStateAsync(CancellationToken cancellationToken)
    {
        var exists = File.Exists(_options.Value.DatabasePath());
        Directory.CreateDirectory(Path.GetDirectoryName(_options.Value.DatabasePath())!);
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // EF Core turns on WAL only for a database it creates itself; this connection may have created the file already.
        // WAL lets the online backup and readers run while the application writes. The mode is stored in the file.
        await context.Database.ExecuteSqlRawAsync(UseWriteAheadLogSql, cancellationToken);
        var known = context.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        return new DatabaseState(
            exists,
            HasMigrationLock: await CountLockRowsAsync(context, cancellationToken) > 0,
            PendingMigrations: known.Except(applied).Order(StringComparer.Ordinal).ToList(),
            UnknownMigrations: applied.Except(known).Order(StringComparer.Ordinal).ToList());
    }

    public async Task<int> MigrateAsync(CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(cancellationToken);
        EnsureMigratable(state);
        if (state.PendingMigrations.Count == 0)
        {
            return 0;
        }

        var backup = state.Exists ? _backup.BackUp(BackupKind.PreMigration) : null;
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await context.Database.MigrateAsync(cancellationToken);
        }
        catch (SqliteException exception)
        {
            var restoreHint = backup is null
                ? "The database was new; remove it and start again."
                : $"The backup {backup.FileName} in {_options.Value.BackupsDirectory()} holds the database from before the migration; restore it to go back.";
            throw new DatabaseStartException($"Applying the database migrations failed: {exception.Message} {restoreHint}", exception);
        }

        LogMigrationsApplied(_logger, state.PendingMigrations.Count, state.PendingMigrations[^1]);
        return state.PendingMigrations.Count;
    }

    public async Task<bool> ReleaseLockAsync(CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        if (await CountLockRowsAsync(context, cancellationToken) == 0)
        {
            return false;
        }

        await context.Database.ExecuteSqlRawAsync(DeleteLockRowsSql, cancellationToken);
        LogLockReleased(_logger);
        return true;
    }

    public static void EnsureMigratable(DatabaseState state)
    {
        if (state.HasMigrationLock)
        {
            throw new DatabaseStartException(
                "The database holds a migration lock that an interrupted migration left behind. "
                + "Make sure no other CretFlow process is running, then run the command `migrate --release-lock` and start again.");
        }

        if (state.UnknownMigrations.Count > 0)
        {
            throw new DatabaseStartException(
                $"The database schema is newer than this version of CretFlow: it was created by a version with the migration {state.UnknownMigrations[^1]}. "
                + "Start that version or a newer one, or restore a backup taken before the upgrade.");
        }
    }

    private static async Task<int> CountLockRowsAsync(CretFlowDbContext context, CancellationToken cancellationToken)
    {
        var lockTables = await context.Database
            .SqlQueryRaw<int>(CountLockTablesSql)
            .SingleAsync(cancellationToken);
        if (lockTables == 0)
        {
            return 0;
        }

        return await context.Database
            .SqlQueryRaw<int>(CountLockRowsSql)
            .SingleAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied {Count} database migrations, up to {LastMigration}")]
    private static partial void LogMigrationsApplied(ILogger logger, int count, string lastMigration);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The database migration lock was removed")]
    private static partial void LogLockReleased(ILogger logger);
}
