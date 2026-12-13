using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Loads the flow and its chain. Only an active flow runs. A definition whose nodes do not form a chain the executor can
// run (one trigger, at least one processor, one action, joined in a line, each a known type with its run behaviour) is
// a failed run; the definition endpoint refuses such a definition, so this guards against a type that went away.
internal sealed class LoadFlowStep(
    IFlowRepository flows,
    IUnitOfWork unitOfWork,
    NodeTypeCatalogue catalogue,
    ILinkRepository links,
    IAccessTokenSource tokens,
    TimeProvider timeProvider,
    RunProgress progress) : IRunStep
{
    private readonly IFlowRepository _flows = flows;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly ILinkRepository _links = links;
    private readonly IAccessTokenSource _tokens = tokens;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly RunProgress _progress = progress;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(run.FlowId, cancellationToken);

        // The run's own saves never write the flow; the finish reads it again, fresh.
        _unitOfWork.DiscardChanges();
        if (flow is null)
        {
            run.NotStarted(RunNotStartedReason.FlowNotFound);
            return;
        }

        if (flow.State is not FlowState.Active)
        {
            run.NotStarted(RunNotStartedReason.FlowNotActive);
            return;
        }

        run.Run = Run.Start(Guid.NewGuid(), flow.Id, flow.Name, flow.DefinitionVersion, run.RequestedReason, run.StartedAt);
        run.CursorJson = flow.CursorJson;
        run.NextRebaselineAt = flow.NextRebaselineAt;
        run.Context = new NodeRunContext(flow.Id, _tokens, _timeProvider, _links, _progress, run.Stopping);
        run.Chain = Chain(flow);
        run.Guard.Load(flow);
        if (run.Chain is null)
        {
            run.Fail(RunNotes.DefinitionNotRunnable);
        }
    }

    private FlowChain? Chain(Flow flow)
    {
        FlowDefinition definition;
        try
        {
            definition = flow.Definition;
        }
        catch (JsonException)
        {
            return null;
        }

        var nodes = new Dictionary<string, ChainNode>(StringComparer.Ordinal);
        foreach (var node in definition.Nodes)
        {
            if (_catalogue.Find(node.Type) is not { } type || !nodes.TryAdd(node.Id, new ChainNode(node.Id, node.ConnectionId ?? Guid.Empty, node.Settings, type)))
            {
                return null;
            }
        }

        var triggers = nodes.Values.Where(node => node.Type is ITriggerNode { Kind: NodeKind.Trigger }).ToList();
        if (triggers.Count != 1)
        {
            return null;
        }

        var line = new List<ChainNode> { triggers[0] };
        while (true)
        {
            var current = line[^1];
            var next = definition.Edges.Where(edge => edge.From == current.Id).ToList();
            if (next.Count == 0)
            {
                break;
            }

            if (next.Count > 1 || !nodes.TryGetValue(next[0].To, out var following) || line.Contains(following))
            {
                return null;
            }

            line.Add(following);
        }

        var processors = line.Skip(1).SkipLast(1).ToList();
        var isRunnable = line.Count == nodes.Count
            && line.Count >= 3
            && line[^1].Type is IActionNode { Kind: NodeKind.Action }
            && processors.All(node => node.Type is IProcessorNode { Kind: NodeKind.Processor });
        return isRunnable ? new FlowChain(line[0], processors, line[^1]) : null;
    }
}
