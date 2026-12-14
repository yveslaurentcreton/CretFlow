using CretFlow.Api.Data;

namespace CretFlow.Api.Flows;

// Enables a disabled flow (REQ-017). Its stored definition must still hold: a connection that lacks a scope the
// definition needs keeps the flow disabled until it is re-authorized (REQ-007). The cursor, links and retry set stay
// as they were, so the first run continues where the flow stopped. A transition the flow's state does not allow throws
// FlowTransitionException, which the flows group answers with 409. A save that loses to another writer of the flow,
// such as a run that recorded itself, is tried once more on fresh data.
internal sealed partial class EnableFlow(
    IFlowRepository flows,
    FlowDefinitionValidator validator,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<EnableFlow> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowDefinitionValidator _validator = validator;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<EnableFlow> _logger = logger;

    public Task<FlowStateOutcome> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        FlowStateChange.TwiceAsync(_unitOfWork, () => EnableAsync(id, cancellationToken));

    private async Task<FlowStateOutcome> EnableAsync(Guid id, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new FlowStateOutcome.NotFound();
        }

        flow.Enable(_timeProvider.GetUtcNow().UtcDateTime);
        switch (await _validator.ValidateAsync(flow.Definition, cancellationToken))
        {
            case FlowDefinitionValidation.Invalid invalid:
                _unitOfWork.DiscardChanges();
                return new FlowStateOutcome.DefinitionInvalid(invalid.Problems);
            case FlowDefinitionValidation.ReauthorizationRequired reauthorization:
                _unitOfWork.DiscardChanges();
                return new FlowStateOutcome.ReauthorizationRequired(reauthorization.ConnectionId, reauthorization.Scopes);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogEnabled(_logger, id);
        return new FlowStateOutcome.Changed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} enabled")]
    private static partial void LogEnabled(ILogger logger, Guid flowId);
}

// Disables an active or paused flow (REQ-017): no run starts any more, and a run in progress ends without pausing it.
internal sealed partial class DisableFlow(IFlowRepository flows, IUnitOfWork unitOfWork, ILogger<DisableFlow> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ILogger<DisableFlow> _logger = logger;

    public Task<FlowStateOutcome> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        FlowStateChange.TwiceAsync(_unitOfWork, () => DisableAsync(id, cancellationToken));

    private async Task<FlowStateOutcome> DisableAsync(Guid id, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new FlowStateOutcome.NotFound();
        }

        flow.Disable();
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogDisabled(_logger, id);
        return new FlowStateOutcome.Changed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} disabled")]
    private static partial void LogDisabled(ILogger logger, Guid flowId);
}

internal static class FlowStateChange
{
    // A change that lost its save to another writer is made once more on fresh data; a second loss is a conflict.
    public static async Task<FlowStateOutcome> TwiceAsync(IUnitOfWork unitOfWork, Func<Task<FlowStateOutcome>> change)
    {
        try
        {
            return await change();
        }
        catch (ConcurrentUpdateException)
        {
            unitOfWork.DiscardChanges();
        }

        try
        {
            return await change();
        }
        catch (ConcurrentUpdateException)
        {
            unitOfWork.DiscardChanges();
            return new FlowStateOutcome.Conflict();
        }
    }
}

internal abstract record FlowStateOutcome
{
    private FlowStateOutcome()
    {
    }

    public sealed record Changed : FlowStateOutcome;

    public sealed record NotFound : FlowStateOutcome;

    // The stored definition no longer passes, such as a node type that is gone.
    public sealed record DefinitionInvalid(IReadOnlyList<FlowDefinitionProblem> Problems) : FlowStateOutcome;

    public sealed record ReauthorizationRequired(Guid ConnectionId, IReadOnlyList<string> Scopes) : FlowStateOutcome;

    // Another writer saved the flow twice while its state was changed.
    public sealed record Conflict : FlowStateOutcome;
}
