using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows;

// Saves a definition that the owner edited from the given version (REQ-016). An invalid definition, a version that
// changed meanwhile and a connection that lacks a scope each leave the stored definition and version as they are. A
// save that loses to another writer of the flow, such as a run that recorded itself, is tried once more on fresh data;
// a second loss answers Conflict. A trigger moved onto a source connection that another flow reads is refused, as on
// creation (REQ-015); the check and the save are one step under the ConnectionUseGate.
//
// The save may rename the flow (S-054) by the rule of its creation; the name is not part of the definition, so a rename
// alone keeps the definition's version and adds no earlier version, but it is checked against the version like any
// save. A flow with mirrors keeps its source connection, target connection and target calendar (FlowMirrors): a save
// that changes one of them is refused with ConnectionsFixed. Such a save claims the flow in RunProgress first, so no run
// writes a mirror between the check and the save; a run in progress makes it answer RunInProgress.
internal sealed partial class SaveFlowDefinition(
    IFlowRepository flows,
    FlowDefinitionValidator validator,
    NodeTypeCatalogue catalogue,
    IConnectionUsage usage,
    ConnectionUseGate gate,
    FlowMirrors mirrors,
    RunProgress progress,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<SaveFlowDefinition> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowDefinitionValidator _validator = validator;
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly IConnectionUsage _usage = usage;
    private readonly ConnectionUseGate _gate = gate;
    private readonly FlowMirrors _mirrors = mirrors;
    private readonly RunProgress _progress = progress;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<SaveFlowDefinition> _logger = logger;

    // Whether this save holds the flow's claim in RunProgress, which it releases at its end.
    private bool _claimed;

    public Task<SaveFlowDefinitionOutcome> ExecuteAsync(Guid id, FlowDefinition definition, long expectedVersion, CancellationToken cancellationToken) =>
        ExecuteAsync(id, definition, name: null, expectedVersion, cancellationToken);

    public Task<SaveFlowDefinitionOutcome> ExecuteAsync(Guid id, FlowDefinition definition, string? name, long expectedVersion, CancellationToken cancellationToken) =>
        _gate.RunAsync(() => SaveTwiceAsync(id, definition, name, expectedVersion, cancellationToken), cancellationToken);

    private async Task<SaveFlowDefinitionOutcome> SaveTwiceAsync(Guid id, FlowDefinition definition, string? name, long expectedVersion, CancellationToken cancellationToken)
    {
        try
        {
            return await SaveAsync(id, definition, name, expectedVersion, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }
        finally
        {
            ReleaseClaim(id);
        }

        try
        {
            return await SaveAsync(id, definition, name, expectedVersion, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new SaveFlowDefinitionOutcome.Conflict();
        }
        finally
        {
            ReleaseClaim(id);
        }
    }

    private void ReleaseClaim(Guid id)
    {
        if (_claimed)
        {
            _progress.Finish(id);
            _claimed = false;
        }
    }

    private async Task<SaveFlowDefinitionOutcome> SaveAsync(Guid id, FlowDefinition definition, string? name, long expectedVersion, CancellationToken cancellationToken)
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

        var changed = FlowConnections.Of(flow.Definition, _catalogue, counterpart: definition).Changed(FlowConnections.Of(definition, _catalogue));
        if (changed.Count > 0)
        {
            if (!_progress.TryStart(id))
            {
                return new SaveFlowDefinitionOutcome.RunInProgress();
            }

            _claimed = true;
            if (await _mirrors.AnyAsync(id, cancellationToken))
            {
                return new SaveFlowDefinitionOutcome.ConnectionsFixed(changed);
            }
        }

        if (SourceOf(definition) is { } sourceId && await _usage.FindSourceReaderAsync(sourceId, id, cancellationToken) is { } reader)
        {
            return new SaveFlowDefinitionOutcome.SourceInUse(reader.Id, reader.Name);
        }

        if (validation is FlowDefinitionValidation.ReauthorizationRequired reauthorization)
        {
            return new SaveFlowDefinitionOutcome.ReauthorizationRequired(reauthorization.ConnectionId, reauthorization.Scopes);
        }

        var earlier = flow.SaveDefinition(definition, _timeProvider.GetUtcNow().UtcDateTime);
        if (earlier is not null)
        {
            _flows.AddVersion(earlier);
        }

        if (name is not null)
        {
            flow.Rename(name);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogSaved(_logger, id, flow.DefinitionVersion);
        return new SaveFlowDefinitionOutcome.Saved(flow.DefinitionVersion, flow.Name);
    }

    // The connection of the valid definition's one trigger, if it has one.
    private Guid? SourceOf(FlowDefinition definition) =>
        definition.Nodes.FirstOrDefault(node => _catalogue.Find(node.Type)?.Kind is NodeKind.Trigger)?.ConnectionId;

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} saved its definition at version {DefinitionVersion}")]
    private static partial void LogSaved(ILogger logger, Guid flowId, long definitionVersion);
}

internal abstract record SaveFlowDefinitionOutcome
{
    private SaveFlowDefinitionOutcome()
    {
    }

    public sealed record Saved(long Version, string Name) : SaveFlowDefinitionOutcome;

    public sealed record NotFound : SaveFlowDefinitionOutcome;

    public sealed record Invalid(IReadOnlyList<FlowDefinitionProblem> Problems) : SaveFlowDefinitionOutcome;

    public sealed record VersionChanged(long StoredVersion) : SaveFlowDefinitionOutcome;

    public sealed record ReauthorizationRequired(Guid ConnectionId, IReadOnlyList<string> Scopes) : SaveFlowDefinitionOutcome;

    // Another flow already reads the definition's source connection.
    public sealed record SourceInUse(Guid FlowId, string FlowName) : SaveFlowDefinitionOutcome;

    // The flow has mirrors, and the definition changes its source connection, target connection or target calendar,
    // named in Changed by FlowConnections' names.
    public sealed record ConnectionsFixed(IReadOnlyList<string> Changed) : SaveFlowDefinitionOutcome;

    // The definition changes the connections, and a run of the flow is in progress: it may be writing mirrors now.
    public sealed record RunInProgress : SaveFlowDefinitionOutcome;

    // Another writer saved the flow twice while the definition was saved.
    public sealed record Conflict : SaveFlowDefinitionOutcome;
}
