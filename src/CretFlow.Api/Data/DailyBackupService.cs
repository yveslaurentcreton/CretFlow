using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Data;

// Makes the check of the daily backup right after the start and then every hour, while this instance holds the
// instance lease. A failed check is logged and made again at the next tick.
internal sealed partial class DailyBackupService(
    BackUpDaily backUpDaily,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<DailyBackupService> logger) : PeriodicBackgroundService(CheckInterval, timeProvider)
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly BackUpDaily _backUpDaily = backUpDaily;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<DailyBackupService> _logger = logger;

    protected override Task OnStartedAsync(CancellationToken stoppingToken) => BackUpIfDueAsync(stoppingToken);

    protected override Task OnTickAsync(CancellationToken stoppingToken) => BackUpIfDueAsync(stoppingToken);

    private async Task BackUpIfDueAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            await _backUpDaily.ExecuteAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            LogDailyBackupFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The daily database backup failed")]
    private static partial void LogDailyBackupFailed(ILogger logger, Exception exception);
}
