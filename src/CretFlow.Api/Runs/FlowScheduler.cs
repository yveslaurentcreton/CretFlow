using CretFlow.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// Checks every 5 seconds for due flows and starts them in the run slots, while this instance holds the instance lease
// (REQ-043, REQ-044). A failed check is logged by its type and made again at the next tick. When the host stops, the
// application's stopping token has already ended the runs' new work; the scheduler then waits for every run under way,
// so a write already sent is saved. It is registered after the lease's service and therefore stopped before it: the
// lease is still held while the runs end.
internal sealed partial class FlowScheduler(
    IServiceScopeFactory scopes,
    RunSlots slots,
    TimeProvider timeProvider,
    ILogger<FlowScheduler> logger) : PeriodicBackgroundService(Period, timeProvider)
{
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly RunSlots _slots = slots;
    private readonly ILogger<FlowScheduler> _logger = logger;

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _slots.WaitForRunsAsync(cancellationToken);
    }

    protected override async Task OnTickAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ScheduleDueFlows>().ExecuteAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or ConcurrentUpdateException)
        {
            LogCheckFailed(_logger, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The check for due flows failed with {ExceptionType}; it is made again in 5 seconds")]
    private static partial void LogCheckFailed(ILogger logger, string? exceptionType);
}
