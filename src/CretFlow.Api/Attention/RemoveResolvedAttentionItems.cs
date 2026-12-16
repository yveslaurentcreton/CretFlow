using CretFlow.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Attention;

// Resolved items are listed for 30 days and deleted afterwards. A pause that comes back opens its resolved item again
// (REQ-048); when that happens between this read and its delete, the save loses on the item's version instead of
// deleting an open item, and the clean-up is made once more on what is stored then.
internal sealed partial class RemoveResolvedAttentionItems(
    IAttentionItemRepository items,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<RemoveResolvedAttentionItems> logger)
{
    private readonly IAttentionItemRepository _items = items;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RemoveResolvedAttentionItems> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RemoveAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            await RemoveAsync(cancellationToken);
        }
    }

    private async Task RemoveAsync(CancellationToken cancellationToken)
    {
        var old = await _items.ListResolvedBeforeAsync(_timeProvider.GetUtcNow().UtcDateTime - AttentionItem.ResolvedRetention, cancellationToken);
        if (old.Count == 0)
        {
            return;
        }

        foreach (var item in old)
        {
            _items.Remove(item);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogRemoved(_logger, old.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} attention items resolved more than 30 days ago were deleted")]
    private static partial void LogRemoved(ILogger logger, int count);
}

// Deletes the old resolved items once a day, while this instance holds the instance lease.
internal sealed partial class ResolvedAttentionCleanup(
    IServiceScopeFactory scopes,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<ResolvedAttentionCleanup> logger) : PeriodicBackgroundService(Interval, timeProvider)
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<ResolvedAttentionCleanup> _logger = logger;

    protected override Task OnStartedAsync(CancellationToken stoppingToken) => RemoveAsync(stoppingToken);

    protected override Task OnTickAsync(CancellationToken stoppingToken) => RemoveAsync(stoppingToken);

    private async Task RemoveAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<RemoveResolvedAttentionItems>().ExecuteAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or ConcurrentUpdateException)
        {
            LogFailed(_logger, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Resolved attention items could not be deleted ({ExceptionType}); the next day tries again")]
    private static partial void LogFailed(ILogger logger, string? exceptionType);
}
