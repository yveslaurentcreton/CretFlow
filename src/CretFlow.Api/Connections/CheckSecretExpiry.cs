using CretFlow.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Connections;

// Raises the secret's expiry item of each connection from 30 days before the secret's expiry date and resolves it when
// the date moved or went (REQ-012). A connection whose item opens or resolves is saved under its version check, so a
// check that read a secret just replaced loses instead of raising an item for the old date. An item that stays open is
// only seen again, without its connection; that save loses on the item's version when the item changed since it was
// read, as when the owner replaced the secret at that moment (S-055). A check that loses is made once more on what is
// stored then; one that loses again is left to the next hour.
internal sealed partial class CheckSecretExpiry(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    ConnectionAttention attention,
    TimeProvider timeProvider,
    ILogger<CheckSecretExpiry> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ConnectionAttention _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<CheckSecretExpiry> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CheckAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            await CheckAsync(cancellationToken);
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var changed = 0;
        foreach (var connection in await _connections.ListAsync(cancellationToken))
        {
            if (await _attention.CheckSecretAsync(connection, now, cancellationToken))
            {
                _connections.MarkChanged(connection);
                changed++;
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (changed > 0)
        {
            LogChecked(_logger, changed);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The secret expiry check opened or resolved {Count} attention items")]
    private static partial void LogChecked(ILogger logger, int count);
}

// Checks the secrets' expiry dates every hour and at the start, while this instance holds the instance lease. A failed
// check is logged by its type and tried again at the next tick.
internal sealed partial class SecretExpiryCheck(
    IServiceScopeFactory scopes,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<SecretExpiryCheck> logger) : PeriodicBackgroundService(Interval, timeProvider)
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<SecretExpiryCheck> _logger = logger;

    protected override Task OnStartedAsync(CancellationToken stoppingToken) => CheckAsync(stoppingToken);

    protected override Task OnTickAsync(CancellationToken stoppingToken) => CheckAsync(stoppingToken);

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CheckSecretExpiry>().ExecuteAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or ConcurrentUpdateException)
        {
            LogFailed(_logger, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The secret expiry dates could not be checked ({ExceptionType}); the next hour tries again")]
    private static partial void LogFailed(ILogger logger, string? exceptionType);
}
