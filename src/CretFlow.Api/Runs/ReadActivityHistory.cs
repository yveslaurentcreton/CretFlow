using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// The activity history as stored (REQ-049, REQ-080): reads only, so outside the instance lease. A title, and the title
// and location values of changed fields, are returned only within the title retention (REQ-059).
internal sealed class ReadActivityHistory(CretFlowDbContext database, IRunRepository runs, RunProgress progress, TimeProvider timeProvider)
{
    public const int MaximumPageSize = 100;
    public const int MaximumSearchResults = 100;
    public const int MaximumSearchLength = 200;
    private const char LikeEscape = '\\';

    private readonly CretFlowDbContext _database = database;
    private readonly IRunRepository _runs = runs;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;

    // Newest first, at most pageSize entries. Runs that changed, skipped and failed nothing and succeeded are folded per
    // flow and clock hour (UTC) into one entry. The page reads the runs in order and ends before the first run that
    // would add an entry to a full page, unless that run started at the same instant as the page's last one, so that
    // Next, the start of the page's oldest run, is an exact cursor for the next page. A quiet hour cut by a page's end
    // continues on the next page as an entry of the same flow and hour.
    public async Task<ListRunsResponse> ListAsync(Guid? flowId, HistoryOutcome? outcome, DateTime? before, int pageSize, CancellationToken cancellationToken)
    {
        var query = _database.Runs.AsNoTracking();
        if (flowId is { } flow)
        {
            query = query.Where(run => run.FlowId == flow);
        }

        if (before is { } cursor)
        {
            query = query.Where(run => run.StartedAt < cursor);
        }

        query = outcome switch
        {
            null => query,
            HistoryOutcome.Failed => query.Where(run => run.Counts.Failed > 0 || run.Outcome == RunOutcome.Failed),
            HistoryOutcome.Interrupted => query.Where(run => run.Outcome == null),
            _ => query.Where(run => run.Outcome == Recorded(outcome.Value)),
        };

        var page = new List<object>();
        var quietHours = new Dictionary<(Guid FlowId, DateTime HourStart), QuietHour>();
        var entries = 0;
        DateTime? last = null;
        var more = false;
        await foreach (var run in query.OrderByDescending(run => run.StartedAt).ThenByDescending(run => run.Id).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var hour = (run.FlowId, HourStart(run.StartedAt));
            var quiet = IsQuiet(run);
            var joins = quiet && quietHours.ContainsKey(hour);
            if (!joins && entries >= pageSize && run.StartedAt != last)
            {
                more = true;
                break;
            }

            last = run.StartedAt;
            if (joins)
            {
                quietHours[hour].Runs++;
            }
            else if (quiet)
            {
                var entry = new QuietHour(run.FlowId, run.FlowName, hour.Item2, run.StartedAt);
                quietHours[hour] = entry;
                page.Add(entry);
                entries++;
            }
            else
            {
                page.Add(run);
                entries++;
            }
        }

        var listed = page.OfType<Run>().ToList();
        var ids = listed.Select(run => run.Id).ToList();
        var nodes = await NodesAsync(ids, cancellationToken);
        var window = await TitleWindowAsync(cancellationToken);
        var failedItems = outcome is HistoryOutcome.Failed
            ? (await _database.RunItems.AsNoTracking().Include(item => item.Fields)
                .Where(item => ids.Contains(item.RunId) && item.Action == RunItemAction.Failed)
                .ToListAsync(cancellationToken))
                .ToLookup(item => item.RunId)
            : null;
        var running = await RunningAsync(listed, cancellationToken);
        var response = page.Select(entry => entry switch
        {
            Run run => (HistoryEntry)new RunEntry(
                run.Id,
                run.FlowId,
                run.FlowName,
                run.FlowVersion,
                RunValues.Name(run.Reason),
                run.Note,
                run.StartedAt,
                Milliseconds(run.Duration),
                OutcomeName(run, running),
                RunCountsResponse.Of(run.Counts),
                nodes[run.Id].ToList(),
                failedItems?[run.Id].OrderBy(item => item.Position).Select(item => ToResponse(item, window)).ToList()),
            QuietHour hour => new QuietEntry(hour.FlowId, hour.FlowName, hour.HourStart, hour.Runs, hour.LastRunAt),
            _ => throw new InvalidOperationException("An entry is a run or a quiet hour."),
        });
        return new ListRunsResponse([.. response], more ? last : null);
    }

    // Null when the run does not exist, or retention removed it.
    public async Task<GetRunResponse?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var run = await _database.Runs.AsNoTracking().FirstOrDefaultAsync(run => run.Id == id, cancellationToken);
        if (run is null)
        {
            return null;
        }

        var nodes = await NodesAsync([run.Id], cancellationToken);
        var window = await TitleWindowAsync(cancellationToken);
        var items = await _database.RunItems.AsNoTracking().Include(item => item.Fields)
            .Where(item => item.RunId == run.Id)
            .OrderBy(item => item.Position)
            .ToListAsync(cancellationToken);
        var running = await RunningAsync([run], cancellationToken);
        return new GetRunResponse(
            run.Id,
            run.FlowId,
            run.FlowName,
            run.FlowVersion,
            RunValues.Name(run.Reason),
            run.Note,
            run.StartedAt,
            Milliseconds(run.Duration),
            OutcomeName(run, running),
            RunCountsResponse.Of(run.Counts),
            [.. nodes[run.Id]],
            [.. items.Select(item => ToResponse(item, window))]);
    }

    // The link's items across runs, newest first, with the link's state; null when neither the link nor any item of it
    // is stored.
    public async Task<LinkHistoryResponse?> LinkHistoryAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var link = await _database.Links.AsNoTracking().FirstOrDefaultAsync(link => link.Id == linkId, cancellationToken);
        var items = await _database.RunItems.AsNoTracking().Include(item => item.Fields)
            .Where(item => item.LinkId == linkId)
            .OrderByDescending(item => item.RecordedAt)
            .ThenByDescending(item => item.Position)
            .ToListAsync(cancellationToken);
        if (link is null && items.Count == 0)
        {
            return null;
        }

        var flowId = link?.FlowId ?? await _database.Runs.AsNoTracking()
            .Where(run => run.Id == items[0].RunId)
            .Select(run => run.FlowId)
            .FirstAsync(cancellationToken);
        var window = await TitleWindowAsync(cancellationToken);
        var state = link is null ? "removed" : RunValues.Name(link.State);
        return new LinkHistoryResponse(linkId, flowId, state, link?.TargetId, [.. items.Select(item => ToResponse(item, window))]);
    }

    // Items whose title contains the text, ignoring the case of ASCII letters, within the title retention; newest first,
    // at most MaximumSearchResults.
    public async Task<SearchRunItemsResponse> SearchAsync(string text, CancellationToken cancellationToken)
    {
        var window = await TitleWindowAsync(cancellationToken);
        if (window.Since is not { } since)
        {
            return new SearchRunItemsResponse([]);
        }

        var pattern = "%" + EscapeLike(text) + "%";
        var items = await _database.RunItems.AsNoTracking().Include(item => item.Fields)
            .Where(item => item.Title != null && item.RecordedAt >= since && EF.Functions.Like(item.Title, pattern, LikeEscape.ToString()))
            .OrderByDescending(item => item.RecordedAt)
            .ThenByDescending(item => item.Position)
            .Take(MaximumSearchResults)
            .ToListAsync(cancellationToken);
        var runIds = items.Select(item => item.RunId).Distinct().ToList();
        var flows = await _database.Runs.AsNoTracking()
            .Where(run => runIds.Contains(run.Id))
            .Select(run => new { run.Id, run.FlowId, run.FlowName })
            .ToDictionaryAsync(run => run.Id, cancellationToken);
        return new SearchRunItemsResponse([.. items.Select(item => new SearchRunItemsResponse.Match(flows[item.RunId].FlowId, flows[item.RunId].FlowName, ToResponse(item, window)))]);
    }

    public static bool IsQuiet(Run run) =>
        run.Outcome is RunOutcome.Succeeded
        && run.Counts is { Created: 0, Updated: 0, Removed: 0, Retired: 0, Recreated: 0, Skipped: 0, Failed: 0 };

    private static DateTime HourStart(DateTime at) => new(at.Year, at.Month, at.Day, at.Hour, 0, 0, DateTimeKind.Utc);

    private static long? Milliseconds(TimeSpan? duration) => duration is { } value ? (long)value.TotalMilliseconds : null;

    private static RunOutcome Recorded(HistoryOutcome outcome) => outcome switch
    {
        HistoryOutcome.Succeeded => RunOutcome.Succeeded,
        HistoryOutcome.FailedItems => RunOutcome.FailedItems,
        HistoryOutcome.Held => RunOutcome.Held,
        HistoryOutcome.Paused => RunOutcome.Paused,
        HistoryOutcome.Throttled => RunOutcome.Throttled,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not a recorded outcome."),
    };

    // A run without an outcome was interrupted (S-044): its process stopped, it lost the lease, or its finish lost its
    // save twice. Only the newest run of a flow whose run is in progress is still running.
    private static string OutcomeName(Run run, IReadOnlySet<Guid> running) =>
        run.Outcome is { } outcome ? RunValues.Name(outcome)
        : running.Contains(run.Id) ? "running"
        : "interrupted";

    private async Task<IReadOnlySet<Guid>> RunningAsync(IReadOnlyList<Run> listed, CancellationToken cancellationToken)
    {
        var running = new HashSet<Guid>();
        foreach (var flowId in listed.Where(run => run.Outcome is null).Select(run => run.FlowId).Distinct())
        {
            if (_progress.IsActive(flowId))
            {
                running.Add(await _database.Runs.AsNoTracking()
                    .Where(run => run.FlowId == flowId)
                    .OrderByDescending(run => run.StartedAt)
                    .Select(run => run.Id)
                    .FirstAsync(cancellationToken));
            }
        }

        return running;
    }

    private async Task<ILookup<Guid, RunNodeResponse>> NodesAsync(IReadOnlyList<Guid> runIds, CancellationToken cancellationToken) =>
        (await _database.RunNodes.AsNoTracking()
            .Where(node => runIds.Contains(node.RunId))
            .ToListAsync(cancellationToken))
            .OrderBy(node => node.Position)
            .ToLookup(
                node => node.RunId,
                node => new RunNodeResponse(node.NodeId, node.Position, RunCountsResponse.Of(node.Counts), (long)node.Duration.TotalMilliseconds, node.Outcome is { } outcome ? RunValues.Name(outcome) : null));

    private async Task<TitleWindow> TitleWindowAsync(CancellationToken cancellationToken)
    {
        var days = await _runs.TitleRetentionDaysAsync(cancellationToken);
        return new TitleWindow(days > 0 ? _timeProvider.GetUtcNow().UtcDateTime.AddDays(-days) : null);
    }

    private static RunItemResponse ToResponse(RunItem item, TitleWindow window)
    {
        var shows = window.Shows(item.RecordedAt);
        return new RunItemResponse(
            item.Id,
            item.RunId,
            item.Position,
            item.RecordedAt,
            RunValues.Name(item.Action),
            item.LinkId,
            item.NodeId,
            shows ? item.Title : null,
            item.EventStartUtc,
            item.ErrorCode,
            [.. item.Fields.OrderBy(field => field.Field).Select(field => IsContent(field.Field) && !shows
                ? new RunItemFieldResponse(RunValues.Name(field.Field), null, null, BeforeKept: false)
                : new RunItemFieldResponse(RunValues.Name(field.Field), field.Before, field.After, field.BeforeKept))]);
    }

    public static bool IsContent(RunItemFieldName field) => field is RunItemFieldName.Title or RunItemFieldName.Location;

    private static string EscapeLike(string text) =>
        text.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);

    // Titles recorded since Since are shown; none when the retention is 0.
    private sealed record TitleWindow(DateTime? Since)
    {
        public bool Shows(DateTime recordedAt) => Since is { } since && recordedAt >= since;
    }

    private sealed class QuietHour(Guid flowId, string flowName, DateTime hourStart, DateTime lastRunAt)
    {
        public Guid FlowId { get; } = flowId;

        public string FlowName { get; } = flowName;

        public DateTime HourStart { get; } = hourStart;

        public DateTime LastRunAt { get; } = lastRunAt;

        public int Runs { get; set; } = 1;
    }
}

// The outcome filter of the list. Failed lists the runs with failed items and the runs that failed as a whole;
// Interrupted the runs that recorded no outcome; the others the runs that recorded that outcome.
internal enum HistoryOutcome
{
    Succeeded,
    FailedItems,
    Held,
    Paused,
    Throttled,
    Failed,
    Interrupted,
}
