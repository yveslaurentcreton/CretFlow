using CretFlow.Api.Data;

namespace CretFlow.Api.Flows;

// Saves a definition that the owner edited from the given version (REQ-016). An invalid definition, a version that
// changed meanwhile and a connection that lacks a scope each leave the stored definition and version as they are. A
// save that loses to another writer of the flow, such as a run that recorded itself, is tried once more on fresh data;
// a second loss answers Conflict.
internal sealed partial class SaveFlowDefinition(
    IFlowRepository flows,
    FlowDefinitionValidator validator,
    FlowVersionHistory history,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<SaveFlowDefinition> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowDefinitionValidator _validator = validator;
    private readonly FlowVersionHistory _history = history;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<SaveFlowDefinition> _logger = logger;

    public async Task<SaveFlowDefinitionOutcome> ExecuteAsync(Guid id, FlowDefinition definition, long expectedVersion, CancellationToken cancellationToken)
    {
        try
        {
            return await SaveAsync(id, definition, expectedVersion, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }

        try
        {
            return await SaveAsync(id, definition, expectedVersion, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new SaveFlowDefinitionOutcome.Conflict();
        }
    }

    private async Task<SaveFlowDefinitionOutcome> SaveAsync(Guid id, FlowDefinition definition, long expectedVersion, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new SaveFlowDefinitionOutcome.NotFound();
        }

        var validation = await _validator.ValidateAsync(definition, cancellationToken);
        if (validation is FlowDefinitionValidation.Invalid invalid)
        {
            return new SaveFlowDefinitionOutcome.Invalid(invalid.Problems);
        }

        if (flow.DefinitionVersion != expectedVersion)
        {
            return new SaveFlowDefinitionOutcome.VersionChanged(flow.DefinitionVersion);
        }

        if (validation is FlowDefinitionValidation.ReauthorizationRequired reauthorization)
        {
            return new SaveFlowDefinitionOutcome.ReauthorizationRequired(reauthorization.ConnectionId, reauthorization.Scopes);
        }

        var earlier = flow.SaveDefinition(definition, _timeProvider.GetUtcNow().UtcDateTime);
        if (earlier is not null)
        {
            _flows.AddVersion(earlier);
            await _history.TrimAsync(id, earlier.Version, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogSaved(_logger, id, flow.DefinitionVersion);
        return new SaveFlowDefinitionOutcome.Saved(flow.DefinitionVersion);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} saved its definition at version {DefinitionVersion}")]
    private static partial void LogSaved(ILogger logger, Guid flowId, long definitionVersion);
}

internal abstract record SaveFlowDefinitionOutcome
{
    private SaveFlowDefinitionOutcome()
    {
    }

    public sealed record Saved(long Version) : SaveFlowDefinitionOutcome;

    public sealed record NotFound : SaveFlowDefinitionOutcome;

    public sealed record Invalid(IReadOnlyList<FlowDefinitionProblem> Problems) : SaveFlowDefinitionOutcome;

    public sealed record VersionChanged(long StoredVersion) : SaveFlowDefinitionOutcome;

    public sealed record ReauthorizationRequired(Guid ConnectionId, IReadOnlyList<string> Scopes) : SaveFlowDefinitionOutcome;

    // Another writer saved the flow twice while the definition was saved.
    public sealed record Conflict : SaveFlowDefinitionOutcome;
}
