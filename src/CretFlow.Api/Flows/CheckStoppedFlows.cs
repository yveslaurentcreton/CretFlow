using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// One check of every flow for being late and stopped (S-039), every minute under the instance lease:
//
// - an active flow late for an hour (FlowStop.LateItemAfter) gets one flow.late attention item, which closes itself
//   once the flow is no longer late (a successful run; disabled; paused, which raises its own item). A flow that became
//   due less than one interval ago waits for that run first (FlowStop.AwaitsItsRun), so that a flow resumed after a
//   long pause gets no item before its first run; one that stays due without a run gets the item;
// - the stop marker is made what the flow's state asks (StopMarker).
//
// The check holds each flow in RunProgress while it looks at it, as a run does, so that no run, delete or removal of the
// flow meets a marker write: a delete in between would remove the marker and the flow, and the insert that follows
// would leave a marker that nothing knows of. A flow whose run or removal is in progress is left for the next check,
// and so is a flow being deleted (DeletionRun and the delete itself remove its marker). A save that loses to another writer leaves that flow for the next check.
// A flow that fails in any other way is logged by its exception's type and does not stop the check of the others.
internal sealed partial class CheckStoppedFlows(
    CretFlowDbContext database,
    IFlowRepository flows,
    IUnitOfWork unitOfWork,
    AttentionItems attention,
    StopMarker marker,
    RunProgress progress,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<CheckStoppedFlows> logger)
{
    private readonly CretFlowDbContext _database = database;
    private readonly IFlowRepository _flows = flows;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AttentionItems _attention = attention;
    private readonly StopMarker _marker = marker;
    private readonly RunProgress _progress = progress;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<CheckStoppedFlows> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var flowIds = await _database.Flows.AsNoTracking()
            .Where(flow => flow.State != FlowState.Deleting)
            .OrderBy(flow => flow.Id)
            .Select(flow => flow.Id)
            .ToListAsync(cancellationToken);
        foreach (var flowId in flowIds)
        {
            if (!_lease.IsHeld || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await CheckAsync(flowId, cancellationToken);
            }
            catch (ConcurrentUpdateException)
            {
                // Saved by another writer meanwhile: the next check reads it again.
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogFlowCheckFailed(_logger, flowId, exception.GetType().FullName);
            }
            finally
            {
                _unitOfWork.DiscardChanges();
            }
        }
    }

    private async Task CheckAsync(Guid flowId, CancellationToken cancellationToken)
    {
        _unitOfWork.DiscardChanges();
        if (!_progress.TryHold(flowId))
        {
            return;
        }

        try
        {
            await CheckHeldAsync(flowId, cancellationToken);
        }
        finally
        {
            _progress.Finish(flowId);
        }
    }

    private async Task CheckHeldAsync(Guid flowId, CancellationToken cancellationToken)
    {
        if (await _flows.FindAsync(flowId, cancellationToken) is not { State: not FlowState.Deleting } flow)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var subject = AttentionSubject.Flow(flowId);
        if (FlowStop.LateFrom(flow) is { } lateFrom && now - lateFrom > FlowStop.LateItemAfter && !FlowStop.AwaitsItsRun(flow, now))
        {
            if (await _attention.RaiseAsync(AttentionKinds.FlowLate, subject, AttentionDetails.None, now, cancellationToken))
            {
                LogLate(_logger, flowId);
            }
        }
        else if (!FlowStop.IsLate(flow, now))
        {
            await _attention.ResolveAsync(AttentionKinds.FlowLate, subject, now, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _marker.SyncAsync(flow, FlowStop.Stopped(flow, now), now, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Flow {FlowId} has had no successful run for an hour past its late time")]
    private static partial void LogLate(ILogger logger, Guid flowId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The check of flow {FlowId} for its stop marker failed with {ExceptionType}; the next check tries again")]
    private static partial void LogFlowCheckFailed(ILogger logger, Guid flowId, string? exceptionType);
}

// Checks every flow once a minute while this instance holds the instance lease.
internal sealed partial class StopMarkerService(
    IServiceScopeFactory scopes,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<StopMarkerService> logger) : PeriodicBackgroundService(Period, timeProvider)
{
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<StopMarkerService> _logger = logger;

    // Any exception: one that escaped would end the service, and by default the host with it.
    protected override async Task OnTickAsync(CancellationToken stoppingToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CheckStoppedFlows>().ExecuteAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
        catch (Exception exception)
        {
            LogCheckFailed(_logger, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The check for stopped flows failed with {ExceptionType}; it is made again in a minute")]
    private static partial void LogCheckFailed(ILogger logger, string? exceptionType);
}

internal static class StopMarkerServiceCollectionExtensions
{
    public static IServiceCollection AddStopMarkers(this IServiceCollection services)
    {
        services.AddSingleton<StopMarkerContents>();
        services.AddScoped<StopMarker>();
        services.AddScoped<CheckStoppedFlows>();
        services.AddHostedService<StopMarkerService>();
        return services;
    }
}
