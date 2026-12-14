using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// Run by the scheduler at every check, before it picks due flows (REQ-011, S-046): every flow paused for its source's
// or its target's re-authorization whose connections are all connected again is resumed and made due now, so it runs at
// once and continues from its cursor, links and retry set as they were. A flow whose connection still needs the owner
// stays paused and costs no token request. A save that loses to another writer of the flow is left for the next check.
internal sealed partial class ResumeFlowsForConnections(
    CretFlowDbContext database,
    IFlowRepository flows,
    IConnectionStates connections,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ResumeFlowsForConnections> logger)
{
    private readonly CretFlowDbContext _database = database;
    private readonly IFlowRepository _flows = flows;
    private readonly IConnectionStates _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ResumeFlowsForConnections> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var paused = await _database.Flows.AsNoTracking()
            .Where(flow => flow.State == FlowState.Paused
                && (flow.PauseReason == PauseReason.SourceReauthorization || flow.PauseReason == PauseReason.TargetReauthorization))
            .Select(flow => new { flow.Id, flow.DefinitionJson })
            .ToListAsync(cancellationToken);
        if (paused.Count == 0)
        {
            return;
        }

        var named = paused.ToDictionary(flow => flow.Id, flow => ConnectionsOf(flow.DefinitionJson));
        var states = await _connections.GetStatesAsync([.. named.Values.SelectMany(ids => ids).Distinct()], cancellationToken);
        foreach (var (flowId, connectionIds) in named)
        {
            if (connectionIds.Count > 0 && connectionIds.All(id => states.GetValueOrDefault(id) is ConnectionState.Connected))
            {
                await ResumeAsync(flowId, cancellationToken);
            }
        }
    }

    private async Task ResumeAsync(Guid flowId, CancellationToken cancellationToken)
    {
        _unitOfWork.DiscardChanges();
        var flow = await _flows.FindAsync(flowId, cancellationToken);
        if (flow is not { State: FlowState.Paused, PauseReason: PauseReason.SourceReauthorization or PauseReason.TargetReauthorization })
        {
            return;
        }

        flow.Resume();
        flow.MakeDue(_timeProvider.GetUtcNow().UtcDateTime);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            LogResumed(_logger, flowId);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }
    }

    // The connections the flow's nodes name; none for a definition that cannot be read.
    private static List<Guid> ConnectionsOf(string definitionJson)
    {
        try
        {
            return [.. FlowDefinition.FromJson(definitionJson).Nodes.Select(node => node.ConnectionId).OfType<Guid>().Distinct()];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} resumed: its connections are connected again")]
    private static partial void LogResumed(ILogger logger, Guid flowId);
}
