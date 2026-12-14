using CretFlow.Api.Data;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// Whether a flow has mirrors on its target, which fixes its source connection, its target connection and its target
// calendar (S-054, REQ-015): after a changed target, the old calendar's mirrors would stay behind and "remove" would
// look for them in the new calendar. Anything the flow may have written counts, whatever the flow's state, so neither
// disabling the flow nor saving between two runs frees its connections:
//
// - a link, active or retired: a mirror the flow knows of, or one it no longer changes but that is still there;
// - a retry item: a write that failed, or whose answer was lost, may have reached the target;
// - a run without an outcome: a run in progress or one that stopped part way may have written before it saved;
// - the stop marker's event.
//
// A run in progress is kept out by the caller's claim of the flow in RunProgress, so no run writes between this check
// and the save that relies on it.
internal sealed class FlowMirrors(CretFlowDbContext database)
{
    private readonly CretFlowDbContext _database = database;

    public async Task<bool> AnyAsync(Guid flowId, CancellationToken cancellationToken) =>
        await _database.Links.AsNoTracking().AnyAsync(link => link.FlowId == flowId, cancellationToken)
        || await _database.RetryItems.AsNoTracking().AnyAsync(item => item.FlowId == flowId, cancellationToken)
        || await _database.Runs.AsNoTracking().AnyAsync(run => run.FlowId == flowId && run.Outcome == null, cancellationToken)
        || await _database.Flows.AsNoTracking().AnyAsync(flow => flow.Id == flowId && flow.MarkerEventId != null, cancellationToken);
}

// The connections and the calendar that FlowMirrors fixes, as one definition names them.
internal sealed record FlowConnections(Guid? SourceConnectionId, Guid? TargetConnectionId, string? TargetCalendarId)
{
    public const string Source = "sourceConnection";
    public const string Target = "targetConnection";
    public const string Calendar = "targetCalendar";

    // The stored definition is read with the saved one as its counterpart: a stored trigger or action whose node type is
    // gone (a definition that cannot run, S-046) is found by the id of the counterpart's node of that kind, so that the
    // owner can correct the definition while its connections stay fixed. Only a node of an unknown type is taken that
    // way; one of a known type is never matched by id.
    public static FlowConnections Of(FlowDefinition definition, NodeTypeCatalogue catalogue, FlowDefinition? counterpart = null)
    {
        var trigger = NodeOf(definition, catalogue, NodeKind.Trigger, counterpart);
        var action = NodeOf(definition, catalogue, NodeKind.Action, counterpart);
        var calendar = action?.Settings is { ValueKind: System.Text.Json.JsonValueKind.Object } settings
            && settings.TryGetProperty(GoogleCalendarMirrorSettings.CalendarIdName, out var value)
            && value.ValueKind is System.Text.Json.JsonValueKind.String
                ? value.GetString()
                : null;
        return new FlowConnections(trigger?.ConnectionId, action?.ConnectionId, calendar);
    }

    private static FlowNode? NodeOf(FlowDefinition definition, NodeTypeCatalogue catalogue, NodeKind kind, FlowDefinition? counterpart) =>
        definition.Nodes.FirstOrDefault(node => catalogue.Find(node.Type)?.Kind == kind)
        ?? (counterpart?.Nodes.FirstOrDefault(node => catalogue.Find(node.Type)?.Kind == kind) is { } match
            ? definition.Nodes.FirstOrDefault(node => node.Id == match.Id && catalogue.Find(node.Type) is null)
            : null);

    // What differs in other, by the names the 409 answer gives; empty when nothing does.
    public IReadOnlyList<string> Changed(FlowConnections other)
    {
        var changed = new List<string>(3);
        if (SourceConnectionId != other.SourceConnectionId)
        {
            changed.Add(Source);
        }

        if (TargetConnectionId != other.TargetConnectionId)
        {
            changed.Add(Target);
        }

        if (!string.Equals(TargetCalendarId, other.TargetCalendarId, StringComparison.Ordinal))
        {
            changed.Add(Calendar);
        }

        return changed;
    }
}

// The answers of a save refused for the flow's fixed connections (S-054).
internal static class FlowConnectionsAnswers
{
    public const string ConnectionsFixed = "connectionsFixed";
    public const string RunInProgress = "runInProgress";

    public static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Refused(SaveFlowDefinitionOutcome outcome) => outcome switch
    {
        SaveFlowDefinitionOutcome.ConnectionsFixed fixedConnections => TypedResults.Problem(
            title: "The flow has mirrors, so its connections and its target calendar cannot change. To mirror another calendar, delete this flow and create a new one.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = ConnectionsFixed, ["changed"] = fixedConnections.Changed }),
        SaveFlowDefinitionOutcome.RunInProgress => TypedResults.Problem(
            title: "A run of the flow is in progress. Try again when it has ended.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = RunInProgress }),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };
}
