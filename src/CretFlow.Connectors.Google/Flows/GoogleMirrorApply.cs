using System.Globalization;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Events;

namespace CretFlow.Connectors.Google.Flows;

// One item applied against its link entry, as the architecture's apply table says (REQ-038 to REQ-041):
//
// - no link: insert with the id of generation 0. On 409 the event is read: CretFlow's own (cf.flow this flow, cf.src
//   this source key) and not cancelled is updated with its etag; cancelled, or not this flow's own, the next generation
//   is inserted, as long as its id exists too. Outcome Created.
// - an active link and another hash: update with the stored etag; on 412 the event is read and updated once more with
//   its new etag; 404, 410 or a cancelled event inserts the next generation. Outcome Updated, or Recreated.
// - a removal, or an upsert the shape filtered out, with an active link: delete; 410 counts as done, and 404 too once the
//   calendar was read and is there (a 404 for a calendar that is gone stops the run). Removed. Only a link whose id is
//   this flow's own for its source key and generation is deleted; any other fails the item (google.notOwnMirror).
//
// The executor never calls the action for an unchanged hash, and the past-side retirement is the reconcile's. The
// handler retries every request after a 5xx or a timeout, so a write whose first attempt succeeded may come back as 409,
// 412 or 410: each lands in a row above. A cancelled event's etag is never needed, so a cancelled event without one
// (GoogleEvent.ETag null) is never a problem. Every write passes the pacer first; throttling waits against the run's
// budget; the client logs every answer that is not a success, and this class adds no line.
internal sealed class GoogleMirrorApply(
    IGoogleCalendarEventsClient events,
    IGoogleCalendarListClient calendars,
    IGoogleCalendarAccessSource calendarAccess,
    GoogleWritePacer pacer,
    INodeRunContext context,
    ApplyRequest request,
    GoogleCalendarMirrorSettings settings)
{
    // The least a throttled answer costs the run's budget, so that Retry-After: 0 without end still ends the run.
    public static readonly TimeSpan MinimumThrottleWait = TimeSpan.FromSeconds(1);

    // Google's backoff for a rate limit without Retry-After: 1 s, doubling, at most 64 s, with up to a second of jitter.
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(64);

    // Generations one apply tries past an id that exists cancelled or as another's event, before the item fails.
    public const int MaximumGenerationsTried = 20;

    private readonly IGoogleCalendarEventsClient _events = events;
    private readonly IGoogleCalendarListClient _calendars = calendars;
    private readonly IGoogleCalendarAccessSource _calendarAccess = calendarAccess;
    private readonly GoogleWritePacer _pacer = pacer;
    private readonly INodeRunContext _context = context;
    private readonly ApplyRequest _request = request;
    private readonly GoogleCalendarMirrorSettings _settings = settings;
    private string? _accessToken;
    private bool _refreshed;
    private int _backoffs;

    public Task<ApplyOutcome> ApplyAsync(CancellationToken cancellationToken) => (_request.Event, _request.Link) switch
    {
        (null, null) => Task.FromResult<ApplyOutcome>(new ApplyOutcome.Removed()),
        (null, { } link) => RemoveAsync(link, cancellationToken),
        ({ } mirror, null) => InsertAsync(mirror, generation: 0, recreating: false, cancellationToken),
        ({ } mirror, { } link) => UpdateAsync(mirror, link, cancellationToken),
    };

    private async Task<ApplyOutcome> RemoveAsync(LinkEntry link, CancellationToken cancellationToken)
    {
        // The id proves the event is this flow's mirror of this source event: only this flow writes the id of its flow
        // id, source key and generation. A link with any other id is never deleted (REQ-036); the item fails.
        if (link.TargetId != MirrorEventId.For(_request.FlowId, _request.SourceKey, link.Generation))
        {
            return new ApplyOutcome.Failed(GoogleMirrorCodes.NotOwnMirror);
        }

        var call = await SendAsync(write: true, (token, ct) => _events.DeleteAsync(token, _settings.CalendarId, link.TargetId, ct), cancellationToken);
        return call switch
        {
            { End: { } end } => end,
            { Answer: GoogleEventAnswer.Deleted or GoogleEventAnswer.Gone } => new ApplyOutcome.Removed(),

            // A purged event, or a calendar that is gone: only a calendar that is there makes the removal done, so that a
            // deleted calendar stops the run instead of dropping the flow's links one by one (REQ-014).
            { Answer: GoogleEventAnswer.NotFound } => await UnexplainedNotFoundAsync(new ApplyOutcome.Removed(), cancellationToken),
            _ => Failed(call.Answer!),
        };
    }

    private async Task<ApplyOutcome> UpdateAsync(MirrorEvent mirror, LinkEntry link, CancellationToken cancellationToken)
    {
        var body = Body(mirror, link.Generation) with { Id = link.TargetId };
        var written = await WriteOverAsync(body, link.Etag, cancellationToken);
        return written switch
        {
            { End: { } end } => end,
            { Event: { } updated } => new ApplyOutcome.Updated(Entry(updated, link.Generation, mirror)),
            _ => await InsertAsync(mirror, link.Generation + 1, recreating: true, cancellationToken),
        };
    }

    // Inserts from the given generation on; an id that exists as this flow's own live mirror is updated instead.
    private async Task<ApplyOutcome> InsertAsync(MirrorEvent mirror, int generation, bool recreating, CancellationToken cancellationToken)
    {
        for (var tried = 0; tried < MaximumGenerationsTried; tried++, generation++)
        {
            var body = Body(mirror, generation);
            var insert = await SendAsync(write: true, (token, ct) => _events.InsertAsync(token, _settings.CalendarId, body, ct), cancellationToken);
            switch (insert)
            {
                case { End: { } end }:
                    return end;
                case { Answer: GoogleEventAnswer.Written written }:
                    return Done(Entry(written.Event, generation, mirror), recreating);
                case { Answer: GoogleEventAnswer.NotFound }:
                    // An insert finds no event to miss: only the calendar can be gone.
                    return new ApplyOutcome.Stop(StopReason.TargetCalendarMissing);
                case { Answer: GoogleEventAnswer.AlreadyExists }:
                    var read = await SendAsync(write: false, (token, ct) => _events.GetAsync(token, _settings.CalendarId, body.Id, ct), cancellationToken);
                    switch (read)
                    {
                        case { End: { } readEnd }:
                            return readEnd;
                        case { Answer: GoogleEventAnswer.Found { Event: { IsCancelled: false } found } } when IsOwn(found):
                            var over = await WriteOverAsync(body, found.ETag, cancellationToken);
                            if (over.End is { } overEnd)
                            {
                                return overEnd;
                            }

                            if (over.Event is { } updated)
                            {
                                return Done(Entry(updated, generation, mirror), recreating);
                            }

                            // Gone between the read and the update: the next generation.
                            continue;
                        case { Answer: GoogleEventAnswer.Found }:
                            // Cancelled, or not this flow's mirror of this source event: left alone.
                            continue;
                        case { Answer: GoogleEventAnswer.NotFound }:
                            return await UnexplainedNotFoundAsync(new ApplyOutcome.Failed(GoogleMirrorCodes.Status(404, null)), cancellationToken);
                        default:
                            return Failed(read.Answer!);
                    }

                default:
                    return Failed(insert.Answer!);
            }
        }

        return new ApplyOutcome.Failed(GoogleMirrorCodes.GenerationsExhausted);
    }

    // An update of an existing event with its etag (read first when none is known); on 412 the event is read and updated
    // once more with its new etag. The stored etag proves the event is the mirror this flow wrote; an event read instead is
    // updated only when it is this flow's own (cf.flow and cf.src). Gone is set when the event is not there to update: 404,
    // 410, found cancelled, or found and not this flow's own.
    private async Task<Overwrite> WriteOverAsync(GoogleEventBody body, string? etag, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (etag is null)
            {
                var read = await SendAsync(write: false, (token, ct) => _events.GetAsync(token, _settings.CalendarId, body.Id, ct), cancellationToken);
                switch (read)
                {
                    case { End: { } end }:
                        return new Overwrite(null, end);
                    case { Answer: GoogleEventAnswer.Found { Event: { IsCancelled: false, ETag: { } current } found } } when IsOwn(found):
                        etag = current;
                        break;
                    case { Answer: GoogleEventAnswer.Found or GoogleEventAnswer.NotFound or GoogleEventAnswer.Gone }:
                        // Cancelled, no longer tagged as this flow's mirror of this source event, or not there: never
                        // written, the next generation is inserted (and an insert that answers 404 finds a missing calendar).
                        return Overwrite.Gone;
                    default:
                        return new Overwrite(null, Failed(read.Answer!));
                }
            }

            var sendEtag = etag;
            var update = await SendAsync(write: true, (token, ct) => _events.UpdateAsync(token, _settings.CalendarId, body.Id, body, sendEtag, ct), cancellationToken);
            switch (update)
            {
                case { End: { } end }:
                    return new Overwrite(null, end);
                case { Answer: GoogleEventAnswer.Written written }:
                    return new Overwrite(written.Event, null);
                case { Answer: GoogleEventAnswer.NotFound or GoogleEventAnswer.Gone }:
                    return Overwrite.Gone;
                case { Answer: GoogleEventAnswer.PreconditionFailed } when attempt == 0:
                    // Changed since the etag was stored, by hand or by an earlier attempt of this very write.
                    etag = null;
                    continue;
                default:
                    return new Overwrite(null, Failed(update.Answer!));
            }
        }
    }

    // A 404 that may mean the calendar is gone: on the read of an event that a 409 has just shown to exist, or on a delete.
    // The calendar is read with the method its calendar access allows: not found stops the run, found gives the outcome
    // the caller names. The read is sent as every other request is (S-046): a rate limit waits against the run's budget
    // and reads again, and a 401 gets one fresh token, shared with the item's other requests. A refusal fails the item
    // with Google's status and reason, and anything else (a 5xx the handler already repeated, no answer) with
    // google.unavailable, for the retry.
    private async Task<ApplyOutcome> UnexplainedNotFoundAsync(ApplyOutcome calendarFound, CancellationToken cancellationToken)
    {
        if (await _calendarAccess.FindCalendarAccessAsync(_request.ConnectionId, cancellationToken) is not { } access)
        {
            return new ApplyOutcome.Failed(GoogleMirrorCodes.NotConnected);
        }

        while (true)
        {
            if (_accessToken is null && Token(await _context.Tokens.GetAccessTokenAsync(_request.ConnectionId, cancellationToken)) is { } noToken)
            {
                return noToken;
            }

            var calendar = await _calendars.GetCalendarAsync(_accessToken!, _settings.CalendarId, access, cancellationToken);
            switch (calendar)
            {
                case GoogleCalendarAnswer.NotFound:
                    return new ApplyOutcome.Stop(StopReason.TargetCalendarMissing);
                case GoogleCalendarAnswer.Calendar:
                    return calendarFound;
                case GoogleCalendarAnswer.Unavailable { RateLimited: true }:
                    var wait = Backoff();
                    if (!await _context.WaitForThrottleAsync(wait < MinimumThrottleWait ? MinimumThrottleWait : wait, cancellationToken))
                    {
                        return new ApplyOutcome.Stop(StopReason.ThrottleBudgetSpent);
                    }

                    continue;
                case GoogleCalendarAnswer.Refused { StatusCode: 401 } when !_refreshed:
                    _refreshed = true;
                    var refused = _accessToken!;
                    _accessToken = null;
                    if (Token(await _context.Tokens.GetFreshAccessTokenAsync(_request.ConnectionId, refused, cancellationToken)) is { } noFreshToken)
                    {
                        return noFreshToken;
                    }

                    continue;
                case GoogleCalendarAnswer.Refused refusedRead:
                    return new ApplyOutcome.Failed(GoogleMirrorCodes.Status(refusedRead.StatusCode, refusedRead.Reason));
                default:
                    return new ApplyOutcome.Failed(GoogleMirrorCodes.Unavailable);
            }
        }
    }

    // One request with what every request needs: a token, the pacer before a write, a wait and the same request again
    // after a rate limit, and after a 401 one fresh token and the same request again. End is set when the item ends here
    // with a stop or a failure.
    private async Task<Call> SendAsync(bool write, Func<string, CancellationToken, Task<GoogleEventAnswer>> send, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (_accessToken is null && Token(await _context.Tokens.GetAccessTokenAsync(_request.ConnectionId, cancellationToken)) is { } noToken)
            {
                return new Call(null, noToken);
            }

            if (write)
            {
                await _pacer.WaitForWriteAsync(_request.ConnectionId, _settings.CalendarId, cancellationToken);
            }

            var answer = await send(_accessToken!, cancellationToken);
            switch (answer)
            {
                case GoogleEventAnswer.RateLimited limited:
                    var wait = limited.RetryAfter ?? Backoff();
                    if (!await _context.WaitForThrottleAsync(wait < MinimumThrottleWait ? MinimumThrottleWait : wait, cancellationToken))
                    {
                        return new Call(null, new ApplyOutcome.Stop(StopReason.ThrottleBudgetSpent));
                    }

                    continue;
                case GoogleEventAnswer.Unauthorized when !_refreshed:
                    _refreshed = true;
                    var refused = _accessToken!;
                    _accessToken = null;
                    if (Token(await _context.Tokens.GetFreshAccessTokenAsync(_request.ConnectionId, refused, cancellationToken)) is { } noFreshToken)
                    {
                        return new Call(null, noFreshToken);
                    }

                    continue;
                case GoogleEventAnswer.QuotaExceeded:
                    return new Call(null, new ApplyOutcome.Stop(StopReason.GoogleQuota));
                case GoogleEventAnswer.Unauthorized or GoogleEventAnswer.Refused or GoogleEventAnswer.Unavailable:
                    return new Call(null, Failed(answer));
                default:
                    return new Call(answer, null);
            }
        }
    }

    // Keeps an issued token; otherwise the end of the item: a stop for re-authorization, or a failure for the retry.
    private ApplyOutcome? Token(AccessTokenResult result)
    {
        switch (result)
        {
            case AccessTokenResult.Issued issued:
                _accessToken = issued.AccessToken;
                return null;
            case AccessTokenResult.ReauthorizationRequired:
                return new ApplyOutcome.Stop(StopReason.TargetReauthorization);
            case AccessTokenResult.TemporarilyUnavailable:
                return new ApplyOutcome.Failed(GoogleMirrorCodes.TokenUnavailable);
            case AccessTokenResult.NotConnected:
                return new ApplyOutcome.Failed(GoogleMirrorCodes.NotConnected);
            default:
                throw new InvalidOperationException($"The token source answered {result.GetType().Name}, which the action does not know.");
        }
    }

    private TimeSpan Backoff()
    {
        var doubled = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(_backoffs++, 6)));
        var jittered = doubled + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
        return jittered > MaximumBackoff ? MaximumBackoff : jittered;
    }

    private bool IsOwn(GoogleEvent found) =>
        found.Tags.TryGetValue(MirrorTags.FlowKey, out var flow) && flow == MirrorTags.FlowValue(_request.FlowId)
        && found.Tags.TryGetValue(MirrorTags.SourceKey, out var source) && source == MirrorTags.SourceHash(_request.SourceKey);

    private GoogleEventBody Body(MirrorEvent mirror, int generation) =>
        MirrorEventMapping.ToBody(_request.FlowId, _request.SourceKey, generation, mirror, _settings.Reminders);

    // What the link store keeps: the ids, the generation, the shape's hash, the etag and the times. The series id is the
    // executor's (ApplyStep), and the change key is not known here.
    private static LinkEntry Entry(GoogleEvent written, int generation, MirrorEvent mirror) => new()
    {
        TargetId = written.Id,
        Generation = generation,
        ContentHash = mirror.ContentHash,
        Etag = written.ETag,
        StartUtc = MirrorEventMapping.Utc(mirror.Start),
        EndUtc = MirrorEventMapping.Utc(mirror.End),
    };

    private static ApplyOutcome Done(LinkEntry entry, bool recreating) =>
        recreating ? new ApplyOutcome.Recreated(entry) : new ApplyOutcome.Created(entry);

    private static ApplyOutcome.Failed Failed(GoogleEventAnswer answer) => new(answer switch
    {
        GoogleEventAnswer.Refused refused => GoogleMirrorCodes.Status(refused.Status, refused.Reason),
        GoogleEventAnswer.Unauthorized => GoogleMirrorCodes.Status(401, null),
        GoogleEventAnswer.Unavailable => GoogleMirrorCodes.Unavailable,
        GoogleEventAnswer.NotFound => GoogleMirrorCodes.Status(404, null),
        GoogleEventAnswer.AlreadyExists => GoogleMirrorCodes.Status(409, null),
        GoogleEventAnswer.Gone => GoogleMirrorCodes.Status(410, null),
        GoogleEventAnswer.PreconditionFailed => GoogleMirrorCodes.Status(412, null),
        _ => GoogleMirrorCodes.Unexpected,
    });

    private sealed record Call(GoogleEventAnswer? Answer, ApplyOutcome? End);

    private sealed record Overwrite(GoogleEvent? Event, ApplyOutcome? End)
    {
        public static Overwrite Gone { get; } = new(null, null);
    }
}

// The codes of a failed item: Google's status and its plain reason, never its text.
internal static class GoogleMirrorCodes
{
    public const string Unavailable = "google.unavailable";
    public const string Unexpected = "google.unexpected";
    public const string GenerationsExhausted = "google.generationsExhausted";
    public const string TokenUnavailable = "token.unavailable";
    public const string NotConnected = "connection.notConnected";
    public const string NotOwnMirror = "google.notOwnMirror";

    public static string Status(int status, string? reason) =>
        reason is null ? $"google.{status.ToString(CultureInfo.InvariantCulture)}" : $"google.{status.ToString(CultureInfo.InvariantCulture)}.{reason}";
}
