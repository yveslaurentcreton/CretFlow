using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using CretFlow.Connectors.Google.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Flows;

// The stop marker on a flow's Google target calendar (REQ-078): one all-day event for today, written like a mirror
// (its own id, sendUpdates=none, no attendees, the tags cf.flow and cf.marker), without reminders whatever the flow's
// reminder option, and transparent, so that it does not make the owner busy. Its id is
// MirrorEventId.For(flow, "cf-marker", generation), and the flow keeps the id, its day and the generation.
//
// The id is saved on the flow before anything is sent, so that a marker that reached Google is always known: a process
// that stops between the write and the save that follows it leaves a flow that knows the id, and the next check finds
// the marker (or writes it) under that same id, or deletes it. Two markers therefore never stay, and none stays for ever.
// A marker that was deleted by hand (cancelled) is written again under the next generation; the next day it is moved
// to that day under the same id. A write that fails is tried at the next check and raises no attention item.
//
// Nothing is sent while the target connection is not connected: a target that needs re-authorization gets no request,
// and its marker, if one is there, is removed once the connection is connected again. A calendar that is gone took its
// marker with it.
internal sealed partial class StopMarker(
    CretFlowDbContext database,
    IUnitOfWork unitOfWork,
    IGoogleCalendarEventsClient events,
    IGoogleCalendarListClient calendars,
    IGoogleCalendarAccessSource calendarAccess,
    GoogleWritePacer pacer,
    IAccessTokenSource tokens,
    IRunHooks hooks,
    StopMarkerContents contents,
    IOptions<CretFlowOptions> options,
    ILogger<StopMarker> logger)
{
    // The source key of the marker's id: no Graph id has this form, so no mirror ever has the marker's id.
    public const string IdSourceKey = "cf-marker";

    // Generations one check tries past an id that exists cancelled or as another event, as the mirror action does.
    private const int MaximumGenerationsTried = 20;

    private static readonly ResourceManager Texts = new("CretFlow.Api.Flows.MarkerTexts", typeof(StopMarker).Assembly);

    private readonly CretFlowDbContext _database = database;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly IGoogleCalendarEventsClient _events = events;
    private readonly IGoogleCalendarListClient _calendars = calendars;
    private readonly IGoogleCalendarAccessSource _calendarAccess = calendarAccess;
    private readonly GoogleWritePacer _pacer = pacer;
    private readonly IAccessTokenSource _tokens = tokens;
    private readonly IRunHooks _hooks = hooks;
    private readonly StopMarkerContents _contents = contents;
    private readonly CretFlowOptions _options = options.Value;
    private readonly ILogger<StopMarker> _logger = logger;

    // Makes the flow's marker what its state asks: one for today while it has stopped for longer than its marker delay
    // for a reason that shows a marker and the marker is on, none otherwise. The flow is read and tracked by the caller;
    // each change to it is saved here, and a save that loses to another writer throws ConcurrentUpdateException, which
    // the caller answers by trying at the next check.
    public async Task SyncAsync(Flow flow, StoppedFlow? stopped, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(flow);
        var target = TargetOf(flow);
        var wanted = stopped is { ShowsMarker: true }
            && flow.State is FlowState.Active or FlowState.Paused
            && target is { Enabled: true }
            && now - stopped.Since > target.Delay;
        if ((!wanted && flow.MarkerEventId is null) || target is null)
        {
            return;
        }

        if (await OpenAsync(target, cancellationToken) is not { } session)
        {
            return;
        }

        if (!wanted)
        {
            if (await DeleteAsync(flow, session, throttle: null, cancellationToken) is MarkerRemoval.Removed)
            {
                flow.MarkerRemoved();
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                _contents.Forget(flow.Id);
                LogRemoved(_logger, flow.Id);
            }

            return;
        }

        await ShowAsync(flow, stopped!, session, now, cancellationToken);
    }

    // For a deletion of the flow: removes the marker the flow knows of from Google, and changes nothing on the flow,
    // which the caller deletes. TargetUnusable when the target connection cannot be used, so nothing was sent. With the
    // removal's run context (throttle), a rate limit is waited for against that run's throttle budget, as a mirror's
    // removal is (S-056), and Throttled when the budget cannot pay the wait; without it, as for "keep", a rate limit
    // fails the removal at once like any other refusal.
    public async Task<MarkerRemoval> RemoveForDeletionAsync(Flow flow, INodeRunContext? throttle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(flow);
        if (flow.MarkerEventId is null)
        {
            return MarkerRemoval.Removed;
        }

        if (TargetOf(flow) is not { } target || await OpenAsync(target, cancellationToken) is not { } session)
        {
            return MarkerRemoval.TargetUnusable;
        }

        var removal = await DeleteAsync(flow, session, throttle, cancellationToken);
        if (removal is MarkerRemoval.Removed)
        {
            _contents.Forget(flow.Id);
            LogRemoved(_logger, flow.Id);
        }

        return removal;
    }

    private async Task ShowAsync(Flow flow, StoppedFlow stopped, Session session, DateTime now, CancellationToken cancellationToken)
    {
        var access = await _calendarAccess.FindCalendarAccessAsync(session.Target.ConnectionId, cancellationToken);
        if (access is not { } calendarAccess)
        {
            return;
        }

        var calendar = await CallAsync(session, write: false, token => _calendars.GetCalendarAsync(token, session.Target.CalendarId, calendarAccess, cancellationToken), cancellationToken);
        switch (calendar)
        {
            case GoogleCalendarAnswer.NotFound:
                // The calendar is gone, and its marker with it.
                if (flow.MarkerEventId is not null)
                {
                    flow.MarkerRemoved();
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                    _contents.Forget(flow.Id);
                }

                return;
            case GoogleCalendarAnswer.Calendar { Item: var found }:
                var zone = Zone(found.TimeZone);
                var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
                var content = Content(flow, stopped, zone, today);
                await WriteAsync(flow, session, content, today, cancellationToken);
                return;
            default:
                return;
        }
    }

    private async Task WriteAsync(Flow flow, Session session, MarkerContent content, DateOnly today, CancellationToken cancellationToken)
    {
        var generation = flow.MarkerGeneration;
        if (flow.MarkerEventId is { } known)
        {
            var read = await CallAsync(session, write: false, token => _events.GetAsync(token, session.Target.CalendarId, known, cancellationToken), cancellationToken);
            switch (read)
            {
                case GoogleEventAnswer.Found { Event: { IsCancelled: false } found } when IsOwn(found, flow.Id):
                    if (flow.MarkerDate == today && _contents.Holds(flow.Id, content))
                    {
                        return;
                    }

                    await UpdateAsync(flow, session, content, today, found, cancellationToken);
                    return;
                case GoogleEventAnswer.Found:
                    // Deleted by hand, or not the marker: the next generation.
                    generation++;
                    break;
                case GoogleEventAnswer.NotFound:
                    // Never written (the process stopped before the write), or purged: written under the same id.
                    break;
                default:
                    return;
            }
        }

        for (var tried = 0; tried < MaximumGenerationsTried; tried++, generation++)
        {
            var id = MirrorEventId.For(flow.Id, IdSourceKey, generation);
            if (flow.MarkerEventId != id)
            {
                flow.MarkerIntended(id, generation);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await _hooks.AtAsync(RunHook.MarkerIntended, flow.Id, cancellationToken);
            }

            var body = Body(flow.Id, id, content, today);
            var insert = await CallAsync(session, write: true, token => _events.InsertAsync(token, session.Target.CalendarId, body, cancellationToken), cancellationToken);
            switch (insert)
            {
                case GoogleEventAnswer.Written:
                    await ShownAsync(flow, content, today, cancellationToken);
                    return;
                case GoogleEventAnswer.AlreadyExists:
                    var read = await CallAsync(session, write: false, token => _events.GetAsync(token, session.Target.CalendarId, id, cancellationToken), cancellationToken);
                    if (read is GoogleEventAnswer.Found { Event: { IsCancelled: false } found } && IsOwn(found, flow.Id))
                    {
                        await UpdateAsync(flow, session, content, today, found, cancellationToken);
                        return;
                    }

                    if (read is GoogleEventAnswer.Found)
                    {
                        continue;
                    }

                    return;
                default:
                    return;
            }
        }
    }

    private async Task UpdateAsync(Flow flow, Session session, MarkerContent content, DateOnly today, GoogleEvent found, CancellationToken cancellationToken)
    {
        var body = Body(flow.Id, found.Id, content, today);
        var update = await CallAsync(session, write: true, token => _events.UpdateAsync(token, session.Target.CalendarId, found.Id, body, found.ETag!, cancellationToken), cancellationToken);
        if (update is GoogleEventAnswer.Written)
        {
            await ShownAsync(flow, content, today, cancellationToken);
        }
    }

    private async Task ShownAsync(Flow flow, MarkerContent content, DateOnly today, CancellationToken cancellationToken)
    {
        await _hooks.AtAsync(RunHook.AfterMarkerWrite, flow.Id, cancellationToken);
        flow.MarkerShown(today);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        _contents.Keep(flow.Id, content);
        LogShown(_logger, flow.Id, today);
    }

    // The marker's id is the flow's own by construction, so it is deleted without a read. 410 is done; 404 is a marker
    // that was never written or a calendar that is gone: either way none is there. With throttle, a rate limit waits
    // against its budget and the delete is sent again.
    private async Task<MarkerRemoval> DeleteAsync(Flow flow, Session session, INodeRunContext? throttle, CancellationToken cancellationToken)
    {
        var id = flow.MarkerEventId!;
        var backoffs = 0;
        while (true)
        {
            var deleted = await CallAsync(session, write: true, token => _events.DeleteAsync(token, session.Target.CalendarId, id, cancellationToken), cancellationToken);
            if (deleted is GoogleEventAnswer.RateLimited limited && throttle is not null)
            {
                var wait = GoogleRateLimitWait.AtLeastMinimum(limited.RetryAfter ?? GoogleRateLimitWait.Backoff(backoffs++));
                if (!await throttle.WaitForThrottleAsync(wait, cancellationToken))
                {
                    return MarkerRemoval.Throttled;
                }

                continue;
            }

            if (deleted is not (GoogleEventAnswer.Deleted or GoogleEventAnswer.Gone or GoogleEventAnswer.NotFound))
            {
                return MarkerRemoval.Failed;
            }

            await _hooks.AtAsync(RunHook.AfterMarkerWrite, flow.Id, cancellationToken);
            return MarkerRemoval.Removed;
        }
    }

    // A token for a connected Google connection; null when the connection is not connected (nothing is sent) or no token
    // came.
    private async Task<Session?> OpenAsync(MarkerTarget target, CancellationToken cancellationToken)
    {
        var connected = await _database.Connections.AsNoTracking()
            .AnyAsync(connection => connection.Id == target.ConnectionId && connection.Provider == ProviderKeys.Google && connection.State == ConnectionState.Connected, cancellationToken);
        if (!connected)
        {
            return null;
        }

        return await _tokens.GetAccessTokenAsync(target.ConnectionId, cancellationToken) is AccessTokenResult.Issued issued
            ? new Session(target, issued.AccessToken)
            : null;
    }

    // One request; a write waits on the pacer first. A 401 gets one fresh token and the same request once more. Any other
    // failure, a rate limit included, is the end of this check for the flow; only a deletion's removal of the marker waits
    // for a rate limit (DeleteAsync).
    private async Task<T> CallAsync<T>(Session session, bool write, Func<string, Task<T>> send, CancellationToken cancellationToken)
        where T : class
    {
        while (true)
        {
            if (write)
            {
                await _pacer.WaitForWriteAsync(session.Target.ConnectionId, session.Target.CalendarId, cancellationToken);
            }

            var answer = await send(session.AccessToken);
            var refused = answer is GoogleEventAnswer.Unauthorized or GoogleCalendarAnswer.Refused { StatusCode: 401 };
            if (!refused || session.Refreshed)
            {
                return answer;
            }

            session.Refreshed = true;
            if (await _tokens.GetFreshAccessTokenAsync(session.Target.ConnectionId, session.AccessToken, cancellationToken) is not AccessTokenResult.Issued fresh)
            {
                return answer;
            }

            session.AccessToken = fresh.AccessToken;
        }
    }

    private MarkerContent Content(Flow flow, StoppedFlow stopped, TimeZoneInfo zone, DateOnly today)
    {
        var since = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(stopped.Since, DateTimeKind.Utc), zone);
        var reason = Text("Reason." + (stopped.Reason is { } pause ? pause.ToString() : "Late"));
        var link = new Uri(_options.PublicUri(), $"flows/{flow.Id:D}").AbsoluteUri;
        return new MarkerContent(
            Format("Title", flow.Name),
            Format("Description", Format("Since", since, zone.Id), reason, link),
            today);
    }

    private static GoogleEventBody Body(Guid flowId, string id, MarkerContent content, DateOnly today) => new()
    {
        Id = id,
        Title = content.Title,
        Start = GoogleEventTime.OnDate(today),
        End = GoogleEventTime.OnDate(today.AddDays(1)),
        Transparency = GoogleTransparency.Transparent,
        Description = MirrorEventMapping.EscapeDescription(content.Description),
        Reminders = GoogleEventReminders.None,
        Tags = MirrorTags.ForMarker(flowId),
    };

    // Only cf.flow of this flow and cf.marker make an event this flow's marker, as the target check reads it (S-048).
    private static bool IsOwn(GoogleEvent found, Guid flowId) =>
        found.Tags.TryGetValue(MirrorTags.FlowKey, out var flow) && flow == MirrorTags.FlowValue(flowId) && found.Tags.ContainsKey(MirrorTags.MarkerKey);

    // The calendar's own time zone; UTC when Google gave none, or one this machine does not know.
    private static TimeZoneInfo Zone(string? timeZone) =>
        timeZone is not null && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone) ? zone : TimeZoneInfo.Utc;

    // The Google mirror action's target of the flow, from the stored definition; null when it has none or the
    // definition does not read.
    private static MarkerTarget? TargetOf(Flow flow)
    {
        try
        {
            var node = flow.Definition.Nodes.FirstOrDefault(node => node.Type == GoogleCalendarMirrorNodeType.TypeKey);
            if (node?.ConnectionId is not { } connectionId)
            {
                return null;
            }

            var settings = GoogleCalendarMirrorSettings.Read(node.Settings);
            return new MarkerTarget(connectionId, settings.CalendarId, settings.MarkerEnabled, TimeSpan.FromMinutes(settings.MarkerDelayMinutes));
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    private static string Text(string name) => Texts.GetString(name, CultureInfo.InvariantCulture) ?? throw new InvalidOperationException($"The marker text {name} is missing.");

    private static string Format(string name, params object[] arguments) => string.Format(CultureInfo.InvariantCulture, Text(name), arguments);

    [LoggerMessage(Level = LogLevel.Information, Message = "The stop marker of flow {FlowId} shows on {Date}")]
    private static partial void LogShown(ILogger logger, Guid flowId, DateOnly date);

    [LoggerMessage(Level = LogLevel.Information, Message = "The stop marker of flow {FlowId} is removed")]
    private static partial void LogRemoved(ILogger logger, Guid flowId);

    private sealed record MarkerTarget(Guid ConnectionId, string CalendarId, bool Enabled, TimeSpan Delay);

    private sealed class Session(MarkerTarget target, string accessToken)
    {
        public MarkerTarget Target { get; } = target;

        public string AccessToken { get; set; } = accessToken;

        public bool Refreshed { get; set; }

        public override string ToString() => $"Session {{ ConnectionId = {Target?.ConnectionId} }}";
    }
}

internal enum MarkerRemoval
{
    // Google holds no marker of the flow any more, or the flow had none.
    Removed,

    // Google did not carry the delete out (unavailable, refused, or throttled outside a deletion's removal): tried again
    // later.
    Failed,

    // A deletion's removal: Google asked to wait longer than the removal's throttle budget allows. The removal goes on
    // after an interval, as for a mirror.
    Throttled,

    // The target connection needs re-authorization or is gone: nothing was sent.
    TargetUnusable,
}

// What a marker says. Its text form leaves the description out: it holds nothing private, but no record prints more
// than it must.
internal sealed record MarkerContent(string Title, string Description, DateOnly Date);

// What each flow's marker said when this instance last wrote it, so that a check writes again only when the flow's
// name, the reason or its time changed, or the day did. In memory only: after a start, the first check writes each
// marker once more.
internal sealed class StopMarkerContents
{
    private readonly ConcurrentDictionary<Guid, MarkerContent> _written = new();

    public bool Holds(Guid flowId, MarkerContent content) => _written.TryGetValue(flowId, out var written) && written == content;

    public void Keep(Guid flowId, MarkerContent content) => _written[flowId] = content;

    public void Forget(Guid flowId) => _written.TryRemove(flowId, out _);
}
