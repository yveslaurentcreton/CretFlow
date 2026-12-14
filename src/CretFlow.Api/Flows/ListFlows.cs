using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// Every flow with what the overview's cards show (REQ-047, the data half, as a plain list in M-003): its state, its
// connections and target calendar, the last run and the last change it applied, the mirrors in its window and the
// unanswered invitations among them, whether it is late, and the progress of a run in progress.
internal sealed class ListFlows(CretFlowDbContext database, NodeTypeCatalogue catalogue, RunProgress progress, TimeProvider timeProvider)
{
    // An enabled flow whose last successful run is older than this many intervals is late.
    public const int LateAfterIntervals = 3;

    // The interval of a trigger without one, as the run executor schedules it.
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(2);

    private static readonly RunItemAction[] AppliedActions =
        [RunItemAction.Created, RunItemAction.Updated, RunItemAction.Removed, RunItemAction.Retired, RunItemAction.Recreated];

    private readonly CretFlowDbContext _database = database;
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<IReadOnlyList<FlowListItem>> ExecuteAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var flows = await _database.Flows.AsNoTracking().ToListAsync(cancellationToken);
        var labels = await _database.Connections.AsNoTracking()
            .Select(connection => new { connection.Id, connection.Label })
            .ToDictionaryAsync(connection => connection.Id, connection => connection.Label, cancellationToken);
        var items = new List<FlowListItem>(flows.Count);
        foreach (var flow in flows.OrderBy(flow => flow.Name, StringComparer.OrdinalIgnoreCase).ThenBy(flow => flow.Id))
        {
            items.Add(await DescribeAsync(flow, labels, now, cancellationToken));
        }

        return items;
    }

    // One flow with the same fields as its entry in the list (S-054): GET /api/flows/{id} reads this. Null when the flow
    // does not exist.
    public async Task<FlowListItem?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var flow = await _database.Flows.AsNoTracking().SingleOrDefaultAsync(flow => flow.Id == id, cancellationToken);
        if (flow is null)
        {
            return null;
        }

        var labels = await _database.Connections.AsNoTracking()
            .Select(connection => new { connection.Id, connection.Label })
            .ToDictionaryAsync(connection => connection.Id, connection => connection.Label, cancellationToken);
        return await DescribeAsync(flow, labels, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }

    private async Task<FlowListItem> DescribeAsync(Flow flow, Dictionary<Guid, string> labels, DateTime now, CancellationToken cancellationToken)
    {
        var definition = flow.Definition;
        var trigger = NodeOf(definition, NodeKind.Trigger);
        var action = NodeOf(definition, NodeKind.Action);
        var links = _database.Links.AsNoTracking().Where(link => link.FlowId == flow.Id && link.State == LinkState.Active);
        if (Window(trigger?.Settings, now) is { } window)
        {
            var (start, end) = window;
            links = links.Where(link => link.EndUtc > start && link.StartUtc < end);
        }

        var running = _progress.Find(flow.Id);
        return new FlowListItem
        {
            Flow = flow,
            SourceConnectionId = trigger?.ConnectionId,
            SourceConnectionLabel = Label(labels, trigger?.ConnectionId),
            TargetConnectionId = action?.ConnectionId,
            TargetConnectionLabel = Label(labels, action?.ConnectionId),
            TargetCalendarName = Text(action?.Settings, GoogleCalendarMirrorSettings.CalendarNameName),
            LastChangeAt = await LastChangeAtAsync(flow.Id, cancellationToken),
            MirroredCount = await links.CountAsync(cancellationToken),
            UnansweredCount = await links.CountAsync(link => link.Mark == MirrorMark.Unanswered, cancellationToken),
            LinkCount = await _database.Links.AsNoTracking().CountAsync(link => link.FlowId == flow.Id, cancellationToken),
            Late = flow.State is FlowState.Active && flow.LastSuccessAt is { } lastSuccess && now - lastSuccess > LateAfterIntervals * Interval(trigger?.Settings),
            Progress = running,
        };
    }

    // When the flow's last applied change was recorded: a mirror created, updated, recreated, removed or retired.
    private Task<DateTime?> LastChangeAtAsync(Guid flowId, CancellationToken cancellationToken) =>
        (from item in _database.RunItems
         join run in _database.Runs on item.RunId equals run.Id
         where run.FlowId == flowId && AppliedActions.Contains(item.Action)
         select (DateTime?)item.RecordedAt).MaxAsync(cancellationToken);

    private FlowNode? NodeOf(FlowDefinition definition, NodeKind kind) =>
        definition.Nodes.FirstOrDefault(node => _catalogue.Find(node.Type)?.Kind == kind);

    // The trigger's rolling window around now (REQ-020), when its settings give one.
    private static (DateTime Start, DateTime End)? Window(JsonElement? settings, DateTime now) =>
        Integer(settings, Microsoft365CalendarChangesSettings.DaysBackName) is { } daysBack && Integer(settings, Microsoft365CalendarChangesSettings.DaysAheadName) is { } daysAhead
            ? (now.AddDays(-daysBack), now.AddDays(daysAhead))
            : null;

    private static TimeSpan Interval(JsonElement? settings) =>
        Integer(settings, Microsoft365CalendarChangesSettings.IntervalMinutesName) is { } minutes and > 0 ? TimeSpan.FromMinutes(minutes) : DefaultInterval;

    private static int? Integer(JsonElement? settings, string name) =>
        settings is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var setting) && setting.ValueKind is JsonValueKind.Number && setting.TryGetInt32(out var number)
            ? number
            : null;

    private static string? Text(JsonElement? settings, string name) =>
        settings is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var setting) && setting.ValueKind is JsonValueKind.String
            ? setting.GetString()
            : null;

    private static string? Label(Dictionary<Guid, string> labels, Guid? connectionId) =>
        connectionId is { } id && labels.TryGetValue(id, out var label) ? label : null;
}

internal sealed record FlowListItem
{
    public required Flow Flow { get; init; }

    public required Guid? SourceConnectionId { get; init; }

    public required string? SourceConnectionLabel { get; init; }

    public required Guid? TargetConnectionId { get; init; }

    public required string? TargetConnectionLabel { get; init; }

    public required string? TargetCalendarName { get; init; }

    public required DateTime? LastChangeAt { get; init; }

    public required int MirroredCount { get; init; }

    public required int UnansweredCount { get; init; }

    // Every mirror of the flow, active or retired, in or outside its window: what a deletion with "remove" removes.
    public required int LinkCount { get; init; }

    public required bool Late { get; init; }

    // Null when no run of the flow is in progress.
    public required RunProgressSnapshot? Progress { get; init; }
}
