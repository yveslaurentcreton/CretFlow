using System.Globalization;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Graph;

namespace CretFlow.Connectors.Microsoft365.Flows;

// One read of the default calendar for one run: the access token it uses, refreshed once after a 401, the throttling
// waits against the run's budget, the pages of a round or of its changes, the series it touches and the confirmations
// of removal notices. No error becomes a removal: only a 404 on a confirmation, or an event read by id that is
// cancelled or is now a series master, does. The client logs every answer that is not a success itself; this class
// adds no line and never handles a link beyond passing it on.
internal sealed class Microsoft365CalendarRead(IGraphCalendarClient graph, INodeRunContext context, Guid connectionId)
{
    // The least a throttled answer costs the run's budget, so that Retry-After: 0 without end still ends the run.
    public static readonly TimeSpan MinimumThrottleWait = TimeSpan.FromSeconds(1);

    private readonly IGraphCalendarClient _graph = graph;
    private readonly INodeRunContext _context = context;
    private readonly Guid _connectionId = connectionId;
    private string? _accessToken;
    private bool _refreshed;

    // A new round for the window of today (UTC), every page of it and every series it touches. A refused first request
    // is a failed run, not another round: no state exists yet, and the same request would be refused again.
    public async Task<TriggerResult> SnapshotAsync(Microsoft365CalendarChangesSettings settings, SnapshotReason reason, CancellationToken cancellationToken)
    {
        var window = Microsoft365Window.On(_context.Time.GetUtcNow().UtcDateTime.Date, settings);
        var collected = await CollectAsync((token, ct) => _graph.StartRoundAsync(token, _connectionId, window.StartUtc, window.EndUtc, ct), cancellationToken);
        if (collected.End is { } end)
        {
            return end;
        }

        if (collected.Rejected)
        {
            // A next link of the new round itself: starting yet another round in this run could go on without end.
            return new TriggerResult.Failed(Microsoft365ReadCodes.SyncStateRejected);
        }

        var resolved = await ResolveAsync(collected.Entries, window, isSnapshot: true, cancellationToken);
        if (resolved.End is { } resolvedEnd)
        {
            return resolvedEnd;
        }

        var cursor = new Microsoft365Cursor(collected.DeltaLink!.Value, window.StartUtc, window.EndUtc);
        return new TriggerResult.Read(new TriggerBatch(resolved.Items, cursor.ToJson(), true, window, reason));
    }

    // The changes since the stored delta link. A rejected state (on the stored link or a next link) drops what this read
    // collected and starts a new round in the same call; the stored cursor stays until that round's batch is done.
    public async Task<TriggerResult> OrdinaryAsync(Microsoft365Cursor cursor, GraphLink deltaLink, Microsoft365CalendarChangesSettings settings, CancellationToken cancellationToken)
    {
        var window = new SourceWindow(cursor.WindowStartUtc, cursor.WindowEndUtc);
        var collected = await CollectAsync((token, ct) => _graph.FollowAsync(token, _connectionId, deltaLink, ct), cancellationToken);
        if (collected.End is { } end)
        {
            return end;
        }

        if (collected.Rejected)
        {
            return await SnapshotAsync(settings, SnapshotReason.DeltaRejected, cancellationToken);
        }

        var resolved = await ResolveAsync(collected.Entries, window, isSnapshot: false, cancellationToken);
        if (resolved.End is { } resolvedEnd)
        {
            return resolvedEnd;
        }

        var newCursor = cursor with { DeltaLink = collected.DeltaLink!.Value };
        return new TriggerResult.Read(new TriggerBatch(resolved.Items, newCursor.ToJson(), false, window, null));
    }

    // One event by id, for the retry set: a failure, a stop included, is an unreadable item with its code.
    public async Task<SourceItem> ReadOneAsync(string sourceKey, CancellationToken cancellationToken)
    {
        var confirmed = await ConfirmAsync(sourceKey, cancellationToken);
        return confirmed.Item ?? new SourceUnreadable(sourceKey, Microsoft365ReadCodes.Of(confirmed.End!));
    }

    private async Task<Collected> CollectAsync(Func<string, CancellationToken, Task<GraphDeltaAnswer>> first, CancellationToken cancellationToken)
    {
        var entries = new List<Entry>();
        var call = await SendAsync(first, cancellationToken);
        while (true)
        {
            if (call.End is { } end)
            {
                return new Collected([], null, false, end);
            }

            switch (call.Answer)
            {
                case GraphDeltaAnswer.Page page:
                    _context.ReportRead(page.Events.Count + page.RemovedIds.Count);
                    entries.AddRange(page.Events.Select(graphEvent => new Entry(graphEvent.Id, graphEvent)));
                    entries.AddRange(page.RemovedIds.Select(id => new Entry(id, null)));
                    if (page.DeltaLink is { } delta)
                    {
                        return new Collected(LastPerId(entries), delta, false, null);
                    }

                    var next = page.NextLink!;
                    call = await SendAsync((token, ct) => _graph.FollowAsync(token, _connectionId, next, ct), cancellationToken);
                    break;
                case GraphDeltaAnswer.SyncStateRejected:
                    return new Collected([], null, true, null);
                case GraphDeltaAnswer.Refused refused:
                    return new Collected([], null, false, new TriggerResult.Failed(Microsoft365ReadCodes.Status(refused.Status, refused.Code)));
                case GraphDeltaAnswer.Forbidden forbidden:
                    return new Collected([], null, false, new TriggerResult.Failed(Microsoft365ReadCodes.Status(403, forbidden.Code)));
                case GraphDeltaAnswer.Unauthorized:
                    return new Collected([], null, false, new TriggerResult.Failed(Microsoft365ReadCodes.Unauthorized));
                case GraphDeltaAnswer.Unavailable:
                    return new Collected([], null, false, new TriggerResult.Failed(Microsoft365ReadCodes.Unavailable));
                default:
                    throw new InvalidOperationException($"The Graph client answered {call.Answer!.GetType().Name}, which the trigger does not know.");
            }
        }
    }

    // A page may list an id more than once, and an event as well as its removal: the last entry counts, in its place.
    private static List<Entry> LastPerId(List<Entry> entries)
    {
        var last = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < entries.Count; index++)
        {
            last[entries[index].Id] = index;
        }

        return [.. entries.Where((entry, index) => last[entry.Id] == index)];
    }

    private async Task<Resolved> ResolveAsync(List<Entry> entries, SourceWindow window, bool isSnapshot, CancellationToken cancellationToken)
    {
        var items = new ItemSet();
        var touched = new List<string>();
        var carried = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var withoutDetails = new List<string>();
        var toConfirm = new List<string>();

        void Touch(string seriesId, string? carriedId)
        {
            if (!carried.TryGetValue(seriesId, out var ids))
            {
                ids = [];
                carried[seriesId] = ids;
                touched.Add(seriesId);
            }

            if (carriedId is not null)
            {
                ids.Add(carriedId);
            }
        }

        foreach (var entry in entries)
        {
            switch (entry.Event)
            {
                case { Type: GraphEventType.SeriesMaster } master:
                    Touch(master.Id, null);
                    if (!isSnapshot && await _context.HasActiveLinkAsync(master.Id, cancellationToken))
                    {
                        // A single event made recurring keeps its id, now the master's: its old mirror is confirmed.
                        toConfirm.Add(master.Id);
                    }

                    break;
                case { SeriesMasterId: { } seriesId }:
                    // Nothing the delta carried for a series is used beyond its ids: the series' instances say the rest.
                    Touch(seriesId, entry.Id);
                    break;
                case { HasDetails: false }:
                    withoutDetails.Add(entry.Id);
                    break;
                case { } single:
                    items.Set(Item(single));
                    break;
                default:
                    // A removal notice: confirmed when the id is linked, a touch when it is the series of links, and
                    // dropped otherwise (REQ-024).
                    if (await _context.HasActiveLinkAsync(entry.Id, cancellationToken))
                    {
                        toConfirm.Add(entry.Id);
                    }
                    else if ((await _context.ActiveSourceKeysOfSeriesAsync(entry.Id, cancellationToken)).Count > 0)
                    {
                        Touch(entry.Id, null);
                    }

                    break;
            }
        }

        foreach (var id in withoutDetails)
        {
            // Graph has just listed the event: a 404 now may be a delay inside Graph, not a deletion, so the item stays
            // owed (a retry reads it again by id, and a deleted event comes as a removal notice in a later round).
            var read = await ConfirmAsync(id, cancellationToken, notFoundIsRemoval: false);
            if (read.End is TriggerResult.Stop stop)
            {
                return new Resolved([], stop);
            }

            items.Set(read.Item ?? new SourceUnreadable(id, Microsoft365ReadCodes.Of(read.End!)));
        }

        var fromSeries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seriesId in touched)
        {
            var instances = await InstancesAsync(seriesId, window, cancellationToken);
            switch (instances)
            {
                case { End: { } end }:
                    return new Resolved([], end);
                case { Events: { } events }:
                    foreach (var occurrence in events.Where(occurrence => occurrence.Type != GraphEventType.SeriesMaster))
                    {
                        items.Set(Item(occurrence));
                        fromSeries.Add(occurrence.Id);
                    }

                    if (!isSnapshot)
                    {
                        // A cancelled occurrence, a shortened or a deleted series, or an exception moved out of the
                        // window: every active link the answer lacks is confirmed like a removal notice.
                        toConfirm.AddRange((await _context.ActiveSourceKeysOfSeriesAsync(seriesId, cancellationToken)).Where(key => !fromSeries.Contains(key)));
                    }

                    break;
                case { IsNotFound: true }:
                    if (!isSnapshot)
                    {
                        toConfirm.AddRange(await _context.ActiveSourceKeysOfSeriesAsync(seriesId, cancellationToken));
                    }

                    break;
                case { UnreadableCode: { } code }:
                    // Only this series is unreadable: each of its items goes to the retry set, the rest of the batch on.
                    foreach (var id in carried[seriesId].Concat(await _context.ActiveSourceKeysOfSeriesAsync(seriesId, cancellationToken)))
                    {
                        items.Set(new SourceUnreadable(id, code));
                        fromSeries.Add(id);
                    }

                    break;
            }
        }

        foreach (var id in toConfirm.Distinct(StringComparer.Ordinal).Where(id => !items.Contains(id)))
        {
            var confirmed = await ConfirmAsync(id, cancellationToken);
            if (confirmed.End is TriggerResult.Stop stop)
            {
                return new Resolved([], stop);
            }

            items.Set(confirmed.Item ?? new SourceUnreadable(id, Microsoft365ReadCodes.Of(confirmed.End!)));
        }

        return new Resolved(items.InOrder, null);
    }

    // GET /me/events/{id}: 404 (where notFoundIsRemoval) or a cancelled event is a removal, any other event an upsert
    // with its current data (also outside the window); every failure but a stop of the run is an End with the code for
    // an unreadable item.
    private async Task<Confirmed> ConfirmAsync(string id, CancellationToken cancellationToken, bool notFoundIsRemoval = true)
    {
        var call = await SendAsync((token, ct) => _graph.GetEventAsync(token, _connectionId, id, ct), cancellationToken);
        return call switch
        {
            { End: { } end } => new Confirmed(null, end),
            { Answer: GraphEventAnswer.Found found } => new Confirmed(Item(found.Event), null),
            { Answer: GraphEventAnswer.NotFound } when notFoundIsRemoval => new Confirmed(new SourceRemoval(id), null),
            { Answer: GraphEventAnswer.NotFound } => new Confirmed(null, new TriggerResult.Failed(Microsoft365ReadCodes.Status(404, null))),
            { Answer: GraphEventAnswer.Refused refused } => new Confirmed(null, new TriggerResult.Failed(Microsoft365ReadCodes.Status(refused.Status, refused.Code))),
            { Answer: GraphEventAnswer.Forbidden forbidden } => new Confirmed(null, new TriggerResult.Failed(Microsoft365ReadCodes.Status(403, forbidden.Code))),
            { Answer: GraphEventAnswer.Unauthorized } => new Confirmed(null, new TriggerResult.Failed(Microsoft365ReadCodes.Unauthorized)),
            { Answer: GraphEventAnswer.Unavailable } => new Confirmed(null, new TriggerResult.Failed(Microsoft365ReadCodes.Unavailable)),
            _ => throw new InvalidOperationException($"The Graph client answered {call.Answer!.GetType().Name}, which the trigger does not know."),
        };
    }

    // Every page of a series' occurrences and exceptions in the window. Unavailable ends the run as failed, so the next
    // run reads the same round again; a refusal or 403 makes only this series unreadable.
    private async Task<SeriesRead> InstancesAsync(string seriesId, SourceWindow window, CancellationToken cancellationToken)
    {
        var events = new List<GraphEvent>();
        GraphLink? next = null;
        while (true)
        {
            var link = next;
            var call = await SendAsync((token, ct) => _graph.ListInstancesAsync(token, _connectionId, seriesId, window.StartUtc, window.EndUtc, link, ct), cancellationToken);
            switch (call)
            {
                case { End: { } end }:
                    return new SeriesRead(null, false, null, end);
                case { Answer: GraphInstancesAnswer.Page page }:
                    _context.ReportRead(page.Events.Count);
                    events.AddRange(page.Events);
                    if (page.NextLink is null)
                    {
                        return new SeriesRead(events, false, null, null);
                    }

                    next = page.NextLink;
                    break;
                case { Answer: GraphInstancesAnswer.NotFound }:
                    return new SeriesRead(null, true, null, null);
                case { Answer: GraphInstancesAnswer.Refused refused }:
                    return new SeriesRead(null, false, Microsoft365ReadCodes.Status(refused.Status, refused.Code), null);
                case { Answer: GraphInstancesAnswer.Forbidden forbidden }:
                    return new SeriesRead(null, false, Microsoft365ReadCodes.Status(403, forbidden.Code), null);
                case { Answer: GraphInstancesAnswer.Unauthorized }:
                    return new SeriesRead(null, false, null, new TriggerResult.Failed(Microsoft365ReadCodes.Unauthorized));
                case { Answer: GraphInstancesAnswer.Unavailable }:
                    return new SeriesRead(null, false, null, new TriggerResult.Failed(Microsoft365ReadCodes.Unavailable));
                default:
                    throw new InvalidOperationException($"The Graph client answered {call.Answer!.GetType().Name}, which the trigger does not know.");
            }
        }
    }

    // One request with what every request needs: a token, a wait and the same request again after throttling (the
    // context refuses a wait the run's budget cannot cover, so a long Retry-After is never waited out), and after a 401
    // one fresh token and the same request again. End is set when the run stops or fails here.
    private async Task<Call<TAnswer>> SendAsync<TAnswer>(Func<string, CancellationToken, Task<TAnswer>> send, CancellationToken cancellationToken)
        where TAnswer : class
    {
        while (true)
        {
            if (_accessToken is null && Token(await _context.Tokens.GetAccessTokenAsync(_connectionId, cancellationToken)) is { } noToken)
            {
                return new Call<TAnswer>(null, noToken);
            }

            var answer = await send(_accessToken!, cancellationToken);
            if (RetryAfter(answer) is { } retryAfter)
            {
                var wait = retryAfter < MinimumThrottleWait ? MinimumThrottleWait : retryAfter;
                if (!await _context.WaitForThrottleAsync(wait, cancellationToken))
                {
                    return new Call<TAnswer>(null, new TriggerResult.Stop(StopReason.ThrottleBudgetSpent));
                }

                continue;
            }

            if (IsUnauthorized(answer) && !_refreshed)
            {
                _refreshed = true;
                var refused = _accessToken!;
                _accessToken = null;
                if (Token(await _context.Tokens.GetFreshAccessTokenAsync(_connectionId, refused, cancellationToken)) is { } noFreshToken)
                {
                    return new Call<TAnswer>(null, noFreshToken);
                }

                continue;
            }

            return new Call<TAnswer>(answer, null);
        }
    }

    // Keeps an issued token; otherwise the end of the run: a stop for re-authorization, or a failed run that the next
    // one repeats.
    private TriggerResult? Token(AccessTokenResult result)
    {
        switch (result)
        {
            case AccessTokenResult.Issued issued:
                _accessToken = issued.AccessToken;
                return null;
            case AccessTokenResult.ReauthorizationRequired:
                return new TriggerResult.Stop(StopReason.SourceReauthorization);
            case AccessTokenResult.TemporarilyUnavailable:
                return new TriggerResult.Failed(Microsoft365ReadCodes.TokenUnavailable);
            case AccessTokenResult.NotConnected:
                return new TriggerResult.Failed(Microsoft365ReadCodes.NotConnected);
            default:
                throw new InvalidOperationException($"The token source answered {result.GetType().Name}, which the trigger does not know.");
        }
    }

    private static TimeSpan? RetryAfter(object answer) => answer switch
    {
        GraphDeltaAnswer.Throttled throttled => throttled.RetryAfter,
        GraphEventAnswer.Throttled throttled => throttled.RetryAfter,
        GraphInstancesAnswer.Throttled throttled => throttled.RetryAfter,
        _ => null,
    };

    private static bool IsUnauthorized(object answer) =>
        answer is GraphDeltaAnswer.Unauthorized or GraphEventAnswer.Unauthorized or GraphInstancesAnswer.Unauthorized;

    // An event read with its details: cancelled is a removal (REQ-023). A series master is never an item: read by id
    // (a single event made recurring keeps its id), its key has nothing left to mirror.
    private static SourceItem Item(GraphEvent graphEvent) =>
        graphEvent.IsCancelled == true || graphEvent.Type == GraphEventType.SeriesMaster
            ? new SourceRemoval(graphEvent.Id)
            : new SourceUpsert(graphEvent.Id, GraphEventMapping.ToCalendarEvent(graphEvent));

    // Event is null for a removal notice.
    private sealed record Entry(string Id, GraphEvent? Event);

    private sealed record Collected(List<Entry> Entries, GraphLink? DeltaLink, bool Rejected, TriggerResult? End);

    private sealed record Resolved(IReadOnlyList<SourceItem> Items, TriggerResult? End);

    private sealed record Confirmed(SourceItem? Item, TriggerResult? End);

    private sealed record SeriesRead(List<GraphEvent>? Events, bool IsNotFound, string? UnreadableCode, TriggerResult? End);

    private sealed record Call<TAnswer>(TAnswer? Answer, TriggerResult? End)
        where TAnswer : class;

    // The batch's items, one per source key: a later item for a key replaces the earlier one in its place.
    private sealed class ItemSet
    {
        private readonly List<string> _order = [];
        private readonly Dictionary<string, SourceItem> _items = new(StringComparer.Ordinal);

        public IReadOnlyList<SourceItem> InOrder => [.. _order.Select(key => _items[key])];

        public bool Contains(string sourceKey) => _items.ContainsKey(sourceKey);

        public void Set(SourceItem item)
        {
            if (!_items.ContainsKey(item.SourceKey))
            {
                _order.Add(item.SourceKey);
            }

            _items[item.SourceKey] = item;
        }
    }
}

// The window of a round started on a day: days back before it and days ahead after it, from midnight UTC.
internal static class Microsoft365Window
{
    public static SourceWindow On(DateTime dayUtc, Microsoft365CalendarChangesSettings settings)
    {
        var day = DateTime.SpecifyKind(dayUtc.Date, DateTimeKind.Utc);
        return new SourceWindow(day.AddDays(-settings.DaysBack), day.AddDays(settings.DaysAhead));
    }
}

// The codes of a failed run or an unreadable item: Graph's status and its plain error code, never its text.
internal static class Microsoft365ReadCodes
{
    public const string Unavailable = "graph.unavailable";
    public const string Unauthorized = "graph.401";
    public const string SyncStateRejected = "graph.syncStateRejected";
    public const string TokenUnavailable = "token.unavailable";
    public const string NotConnected = "connection.notConnected";
    public const string SourceReauthorization = "sourceReauthorization";
    public const string ThrottleBudgetSpent = "throttleBudgetSpent";

    public static string Status(int status, string? code) =>
        code is null ? $"graph.{status.ToString(CultureInfo.InvariantCulture)}" : $"graph.{status.ToString(CultureInfo.InvariantCulture)}.{code}";

    // The code of an item for the end of a confirmation read.
    public static string Of(TriggerResult end) => end switch
    {
        TriggerResult.Failed failed => failed.ErrorCode,
        TriggerResult.Stop { Reason: StopReason.ThrottleBudgetSpent } => ThrottleBudgetSpent,
        TriggerResult.Stop => SourceReauthorization,
        _ => throw new InvalidOperationException($"{end.GetType().Name} is no end of a read."),
    };
}
