using CretFlow.Api.Access;

namespace CretFlow.Api.Data;

// The check behind the daily backup, made at the start and then every hour (DailyBackupService). It writes nothing
// while the instance has no owner: such a backup restores to the first-start screen, and as the newest daily backup it
// would keep the first one that holds the owner a day away. The check goes on every hour, so the first check after
// the owner was created writes the first daily backup.
internal sealed partial class BackUpDaily(
    IServiceScopeFactory scopes,
    DatabaseBackup backup,
    ILogger<BackUpDaily> logger)
{
    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly DatabaseBackup _backup = backup;
    private readonly ILogger<BackUpDaily> _logger = logger;
    private int _saidThatItWaits;

    // The backup written, or null when none was due.
    public async Task<DatabaseBackupFile?> ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await OwnerExistsAsync())
        {
            // Said once per start, not every hour.
            if (Interlocked.Exchange(ref _saidThatItWaits, 1) == 0)
            {
                LogWaitsForTheOwner(_logger);
            }

            return null;
        }

        return _backup.BackUpDailyIfDue();
    }

    // Asked as the first-start screen and the setup code ask it, so that "no owner" means one thing everywhere.
    private async Task<bool> OwnerExistsAsync()
    {
        await using var scope = _scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OwnerUserManager>().FindOwnerAsync() is not null;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "No daily database backup is written while CretFlow has no owner; the hourly check writes the first one once the owner account exists")]
    private static partial void LogWaitsForTheOwner(ILogger logger);
}
