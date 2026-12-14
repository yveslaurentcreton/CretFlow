using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CretFlow.Connectors.Google.Events;
using Microsoft.AspNetCore.WebUtilities;

namespace CretFlow.Api.Tests;

// The events of the fake's calendars, as strict as Google: events.insert with an own id (409 when it exists, also when
// cancelled), events.get (cancelled events included), events.update with If-Match (412 on another etag; a cancelled
// event is revived, or 404 with UpdateOfCancelledEvent), events.delete (410 when cancelled, 404 when unknown) and
// events.list by private extended properties with showDeleted, timeMin (exclusive on the end), timeMax (exclusive on
// the start), maxResults and page tokens. Every write gets a new etag. Beyond Google, every write must carry
// sendUpdates=none and no attendees and every update If-Match: otherwise the fake answers 400 and records a violation.
// All-day dates are read in UTC, the time zone of every fake calendar.
internal sealed partial class FakeGoogleCalendar
{
    private const int DefaultMaxResults = 250;
    private const int MaximumMaxResults = 2500;

    private readonly Dictionary<string, Dictionary<string, JsonObject>> _events = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<FakeViolation> _violations = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<DateTimeOffset>> _writeTimes = new(StringComparer.Ordinal);
    private long _etags;
    private int _handmade;

    // The clock of updated and of the recorded write times; a test passes its fake clock.
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    // Google does not document what an update of a cancelled event does (S-029): Revives by default, NotFound to answer
    // 404 instead.
    public CancelledEventUpdate UpdateOfCancelledEvent { get; set; } = CancelledEventUpdate.Revives;

    // Smaller pages than maxResults asks for, to make a test page through few events.
    public int? EventsPageSize { get; set; }

    // A list shows a cancelled event with its id and status only, all Google guarantees for a deleted event.
    public bool BareCancelledEventsInLists { get; set; }

    // Ids that lists leave out while get still finds them: a list that lags behind the calendar, which Google does not
    // promise against.
    public ConcurrentDictionary<string, bool> HiddenFromLists { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<FakeViolation> Violations => [.. _violations];

    // The time of every insert, update and delete that reached the calendar, refused ones included.
    public IReadOnlyList<DateTimeOffset> WriteTimes(string calendarId) => _writeTimes.TryGetValue(calendarId, out var times) ? [.. times] : [];

    // Every event of the calendar, cancelled ones included.
    public IReadOnlyList<FakeEvent> Events(string calendarId)
    {
        lock (_calendarsLock)
        {
            return _events.TryGetValue(calendarId, out var events) ? [.. events.Values.Select(resource => FakeEvent.From(calendarId, resource))] : [];
        }
    }

    // What the owner sees in Google Calendar.
    public IReadOnlyList<FakeEvent> VisibleEvents(string calendarId) => [.. Events(calendarId).Where(calendarEvent => !calendarEvent.IsCancelled)];

    public FakeEvent? Event(string calendarId, string id) => Events(calendarId).SingleOrDefault(calendarEvent => calendarEvent.Id == id);

    // An event the owner made in Google, untagged unless the test gives tags (another flow's mirror, say), with an id of
    // Google's unless the test gives one.
    public FakeEvent AddOwnEvent(string calendarId, string title, GoogleEventTime start, GoogleEventTime end, IReadOnlyDictionary<string, string>? tags = null, string? id = null)
    {
        var resource = new JsonObject
        {
            ["summary"] = title,
            ["start"] = Time(start),
            ["end"] = Time(end),
            ["eventType"] = "default",
            ["reminders"] = new JsonObject { ["useDefault"] = true },
        };
        if (tags is not null)
        {
            var properties = new JsonObject();
            foreach (var (key, value) in tags)
            {
                properties[key] = value;
            }

            resource["extendedProperties"] = new JsonObject { ["private"] = properties };
        }

        lock (_calendarsLock)
        {
            id ??= $"handmade{++_handmade:D5}";
            var stored = Stored(resource, id, created: null, "confirmed");
            EventsOf(calendarId)[id] = stored;
            return FakeEvent.From(calendarId, stored);
        }
    }

    // The owner renames the event in Google Calendar: a new etag, as any change.
    public FakeEvent EditByHand(string id, string title) => ChangeByHand(id, resource =>
    {
        resource["summary"] = title;
    });

    // The owner deletes the event in Google Calendar: it is cancelled, with a new etag, and stays readable.
    public FakeEvent DeleteByHand(string id) => ChangeByHand(id, resource =>
    {
        if ((string?)resource["status"] == "cancelled")
        {
            throw new InvalidOperationException($"The event {id} is cancelled already.");
        }

        resource["status"] = "cancelled";
    });

    // Google drops a cancelled event for good: get answers 404 and no list shows it.
    public void Purge(string id)
    {
        lock (_calendarsLock)
        {
            var (calendarId, _) = FindEventLocked(id);
            _events[calendarId].Remove(id);
        }
    }

    // The next events requests, of one method if given, answer the fault instead of what they ask for.
    public void FailNext(GoogleFault fault, HttpMethod? method = null, int times = 1, TimeSpan? retryAfter = null)
    {
        var (statusCode, reason) = fault switch
        {
            GoogleFault.RateLimited => (HttpStatusCode.TooManyRequests, "rateLimitExceeded"),
            GoogleFault.RateLimitExceeded => (HttpStatusCode.Forbidden, "rateLimitExceeded"),
            GoogleFault.UserRateLimitExceeded => (HttpStatusCode.Forbidden, "userRateLimitExceeded"),
            GoogleFault.QuotaExceeded => (HttpStatusCode.Forbidden, "quotaExceeded"),
            GoogleFault.Unauthorized => (HttpStatusCode.Unauthorized, "authError"),
            GoogleFault.Unavailable => (HttpStatusCode.ServiceUnavailable, "backendError"),
            GoogleFault.Timeout => (HttpStatusCode.GatewayTimeout, "timeout"),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
        var body = ErrorBody(statusCode, reason);
        for (var attempt = 0; attempt < times; attempt++)
        {
            Script(new ScriptedAnswer(
                request => EventsRequest.From(request) is not null && (method is null || request.Method == method),
                statusCode,
                body,
                retryAfter,
                Hang: fault == GoogleFault.Timeout));
        }
    }

    // The next list requests for a later page (one with a page token) answer the status instead, so that a list ends
    // after its first page; more than once to outlast the HTTP client's own retries of a 5xx.
    public void FailNextLaterPage(HttpStatusCode statusCode, string reason, TimeSpan? retryAfter = null, int times = 1)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            Script(new ScriptedAnswer(
                request => EventsRequest.From(request) is { EventId: null } listed && listed.Method == HttpMethod.Get && listed.Query.ContainsKey("pageToken"),
                statusCode,
                ErrorBody(statusCode, reason),
                retryAfter,
                Hang: false));
        }
    }

    private FakeEvent ChangeByHand(string id, Action<JsonObject> change)
    {
        lock (_calendarsLock)
        {
            var (calendarId, resource) = FindEventLocked(id);
            change(resource);
            resource["etag"] = NextETag();
            resource["updated"] = Rfc3339(Clock.GetUtcNow());
            return FakeEvent.From(calendarId, resource);
        }
    }

    private (string CalendarId, JsonObject Resource) FindEventLocked(string id)
    {
        var found = _events.Where(calendar => calendar.Value.ContainsKey(id)).Select(calendar => (calendar.Key, calendar.Value[id])).ToList();
        return found.Count == 1 ? found[0] : throw new InvalidOperationException($"{found.Count} events have the id {id}.");
    }

    private Dictionary<string, JsonObject> EventsOf(string calendarId)
    {
        if (!_events.TryGetValue(calendarId, out var events))
        {
            events = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            _events[calendarId] = events;
        }

        return events;
    }

    // The fake's own checks, before anything else: a write without sendUpdates=none or with attendees, an update without
    // If-Match.
    private HttpResponseMessage? RefusedWrite(EventsRequest request, CalendarRequest recorded)
    {
        if (request.Method == HttpMethod.Get)
        {
            return null;
        }

        _writeTimes.GetOrAdd(request.CalendarId, _ => new ConcurrentQueue<DateTimeOffset>()).Enqueue(Clock.GetUtcNow());
        var broken = new List<string>();
        if (!request.Query.TryGetValue("sendUpdates", out var sendUpdates) || sendUpdates != "none")
        {
            broken.Add("sendUpdates=none");
        }

        if (recorded.Body is { Length: > 0 } body && ParseObject(body)?.ContainsKey("attendees") == true)
        {
            broken.Add("no attendees");
        }

        if (request.Method == HttpMethod.Put && string.IsNullOrEmpty(recorded.IfMatch))
        {
            broken.Add("If-Match");
        }

        foreach (var rule in broken)
        {
            _violations.Enqueue(new FakeViolation(recorded, rule));
        }

        return broken.Count == 0 ? null : Error(HttpStatusCode.BadRequest, "invalid");
    }

    private HttpResponseMessage AnswerEvents(EventsRequest request, string? body)
    {
        lock (_calendarsLock)
        {
            if (!_calendars.Any(calendar => calendar.Id == request.CalendarId && !calendar.Deleted))
            {
                return Error(HttpStatusCode.NotFound, "notFound");
            }

            var events = EventsOf(request.CalendarId);
            return (request.Method.Method, request.EventId) switch
            {
                ("POST", null) => InsertEvent(events, body),
                ("GET", null) => ListEvents(events, request.Query),
                ("GET", { } id) => events.TryGetValue(id, out var found) ? Ok(found) : Error(HttpStatusCode.NotFound, "notFound"),
                ("PUT", { } id) => UpdateEvent(events, id, body, request.IfMatch),
                ("DELETE", { } id) => DeleteEvent(events, id, request.IfMatch),
                _ => Error(HttpStatusCode.NotFound, "notFound"),
            };
        }
    }

    private HttpResponseMessage InsertEvent(Dictionary<string, JsonObject> events, string? body)
    {
        if (ParseObject(body) is not { } resource)
        {
            return Error(HttpStatusCode.BadRequest, "parseError");
        }

        if (InvalidEvent(resource) is { } invalid)
        {
            return Error(HttpStatusCode.BadRequest, invalid);
        }

        var id = (string?)resource["id"] ?? $"generated{Interlocked.Increment(ref _etags):D5}";
        if (!MirrorEventId.IsValidEventId(id))
        {
            return Error(HttpStatusCode.BadRequest, "invalid");
        }

        if (events.ContainsKey(id))
        {
            return Error(HttpStatusCode.Conflict, "duplicate");
        }

        var stored = Stored(resource, id, created: null, (string?)resource["status"] ?? "confirmed");
        events[id] = stored;
        return Ok(stored);
    }

    private HttpResponseMessage UpdateEvent(Dictionary<string, JsonObject> events, string id, string? body, string? ifMatch)
    {
        if (!events.TryGetValue(id, out var existing)
            || ((string?)existing["status"] == "cancelled" && UpdateOfCancelledEvent == CancelledEventUpdate.NotFound))
        {
            return Error(HttpStatusCode.NotFound, "notFound");
        }

        if (ifMatch != (string?)existing["etag"])
        {
            return Error(HttpStatusCode.PreconditionFailed, "conditionNotMet");
        }

        if (ParseObject(body) is not { } resource)
        {
            return Error(HttpStatusCode.BadRequest, "parseError");
        }

        if (InvalidEvent(resource) is { } invalid)
        {
            return Error(HttpStatusCode.BadRequest, invalid);
        }

        if (((string?)resource["id"] ?? id) != id)
        {
            return Error(HttpStatusCode.BadRequest, "invalid");
        }

        if (((string?)resource["eventType"] ?? "default") != ((string?)existing["eventType"] ?? "default"))
        {
            return Error(HttpStatusCode.BadRequest, "eventTypeRestriction");
        }

        var stored = Stored(resource, id, (string?)existing["created"], (string?)resource["status"] ?? "confirmed");
        events[id] = stored;
        return Ok(stored);
    }

    private HttpResponseMessage DeleteEvent(Dictionary<string, JsonObject> events, string id, string? ifMatch)
    {
        if (!events.TryGetValue(id, out var existing))
        {
            return Error(HttpStatusCode.NotFound, "notFound");
        }

        if ((string?)existing["status"] == "cancelled")
        {
            return Error(HttpStatusCode.Gone, "deleted");
        }

        if (ifMatch is not null && ifMatch != (string?)existing["etag"])
        {
            return Error(HttpStatusCode.PreconditionFailed, "conditionNotMet");
        }

        existing["status"] = "cancelled";
        existing["etag"] = NextETag();
        existing["updated"] = Rfc3339(Clock.GetUtcNow());
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage ListEvents(Dictionary<string, JsonObject> events, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query)
    {
        var properties = new List<(string Key, string Value)>();
        var filters = query.TryGetValue("privateExtendedProperty", out var values) ? values.ToArray() : [];
        foreach (var property in filters)
        {
            var separator = property?.IndexOf('=', StringComparison.Ordinal) ?? -1;
            if (separator <= 0)
            {
                return Error(HttpStatusCode.BadRequest, "invalid");
            }

            properties.Add((property![..separator], property[(separator + 1)..]));
        }

        var timeMin = DateTimeOffset.MinValue;
        var timeMax = DateTimeOffset.MaxValue;
        if ((query.TryGetValue("timeMin", out var min) && !TryRfc3339(min, out timeMin))
            || (query.TryGetValue("timeMax", out var max) && !TryRfc3339(max, out timeMax)))
        {
            return Error(HttpStatusCode.BadRequest, "invalid");
        }

        if (timeMin >= timeMax)
        {
            return Error(HttpStatusCode.BadRequest, "timeRangeEmpty");
        }

        var maxResults = DefaultMaxResults;
        if (query.TryGetValue("maxResults", out var requested) && (!int.TryParse(requested, CultureInfo.InvariantCulture, out maxResults) || maxResults < 1))
        {
            return Error(HttpStatusCode.BadRequest, "invalid");
        }

        var offset = 0;
        if (query.TryGetValue("pageToken", out var pageToken) && !(pageToken.ToString().StartsWith("events-", StringComparison.Ordinal)
            && int.TryParse(pageToken.ToString()["events-".Length..], CultureInfo.InvariantCulture, out offset)))
        {
            return Error(HttpStatusCode.BadRequest, "invalid");
        }

        var showDeleted = query.TryGetValue("showDeleted", out var deleted) && deleted == "true";
        var listed = events.Values
            .Where(resource => showDeleted || (string?)resource["status"] != "cancelled")
            .Where(resource => !HiddenFromLists.ContainsKey((string?)resource["id"] ?? ""))
            .Where(resource => properties.All(property => (string?)resource["extendedProperties"]?["private"]?[property.Key] == property.Value))
            .Where(resource => Bound(resource, "end") > timeMin && Bound(resource, "start") < timeMax)
            .OrderBy(resource => Bound(resource, "start"))
            .ThenBy(resource => (string?)resource["id"], StringComparer.Ordinal)
            .ToList();
        var pageSize = EventsPageSize ?? Math.Min(maxResults, MaximumMaxResults);
        var answer = new JsonObject
        {
            ["kind"] = "calendar#events",
            ["items"] = new JsonArray([.. listed.Skip(offset).Take(pageSize).Select(Listed)]),
        };
        if (offset + pageSize < listed.Count)
        {
            answer["nextPageToken"] = $"events-{offset + pageSize}";
        }

        return Ok(answer);
    }

    private JsonNode Listed(JsonObject resource) => BareCancelledEventsInLists && (string?)resource["status"] == "cancelled"
        ? new JsonObject { ["id"] = (string?)resource["id"], ["status"] = "cancelled" }
        : resource.DeepClone();

    // What Google refuses in an event body; null when it takes it.
    private static string? InvalidEvent(JsonObject resource)
    {
        if (!TryEventTime(resource["start"], out var start) || !TryEventTime(resource["end"], out var end))
        {
            return "required";
        }

        return end < start ? "timeRangeEmpty" : null;
    }

    // An event as Google keeps it: what was written, its id, a new etag, its status and times, and the private
    // properties as Google stores them: a key over 44 characters dropped, a value cut at 1,024.
    private JsonObject Stored(JsonObject written, string id, string? created, string status)
    {
        var now = Rfc3339(Clock.GetUtcNow());
        var resource = (JsonObject)written.DeepClone();
        resource["kind"] = "calendar#event";
        resource["id"] = id;
        resource["etag"] = NextETag();
        resource["status"] = status;
        resource["created"] = created ?? now;
        resource["updated"] = now;
        if (resource["extendedProperties"]?["private"] is JsonObject tags)
        {
            var kept = new JsonObject();
            foreach (var (key, value) in tags)
            {
                if (key.Length <= MirrorTags.MaximumKeyLength && value?.GetValueKind() == JsonValueKind.String)
                {
                    var text = (string)value!;
                    kept[key] = text.Length <= MirrorTags.MaximumValueLength ? text : text[..MirrorTags.MaximumValueLength];
                }
            }

            resource["extendedProperties"]!["private"] = kept;
        }

        return resource;
    }

    private string NextETag() => $"\"{Interlocked.Increment(ref _etags):D16}\"";

    private static DateTimeOffset Bound(JsonObject resource, string name) =>
        TryEventTime(resource[name], out var bound) ? bound : DateTimeOffset.MinValue;

    private static bool TryEventTime(JsonNode? time, out DateTimeOffset value)
    {
        value = default;
        if (time is not JsonObject bound)
        {
            return false;
        }

        if ((string?)bound["date"] is { } date)
        {
            var isDate = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day);
            value = isDate ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : default;
            return isDate;
        }

        return (string?)bound["dateTime"] is { } dateTime && TryRfc3339(dateTime, out value);
    }

    // RFC 3339 with its mandatory offset, as Google requires for timeMin, timeMax and a dateTime without timeZone.
    private static bool TryRfc3339(string? text, out DateTimeOffset value)
    {
        value = default;
        return text is not null && Rfc3339Pattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    private static string Rfc3339(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'", CultureInfo.InvariantCulture);

    private static JsonObject Time(GoogleEventTime time) => time.Date is { } date
        ? new JsonObject { ["date"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }
        : new JsonObject { ["dateTime"] = Rfc3339(new DateTimeOffset(time.DateTimeUtc!.Value)) };

    private static JsonObject? ParseObject(string? body)
    {
        try
        {
            return body is null ? null : JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HttpResponseMessage Ok(JsonObject body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
    };

    private static string ErrorBody(HttpStatusCode statusCode, string reason) =>
        JsonSerializer.Serialize(new { error = new { code = (int)statusCode, message = reason, errors = new[] { new { domain = "global", reason } } } });

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex Rfc3339Pattern();

    // A request on /calendar/v3/calendars/{calendarId}/events[/{eventId}].
    private sealed record EventsRequest(HttpMethod Method, string CalendarId, string? EventId, string? IfMatch, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> Query)
    {
        public static EventsRequest? From(HttpRequestMessage request)
        {
            var segments = request.RequestUri!.AbsolutePath.Split('/');
            if (segments is not ["", "calendar", "v3", "calendars", _, "events", ..] || segments.Length > 7)
            {
                return null;
            }

            var ifMatch = request.Headers.TryGetValues("If-Match", out var values) ? string.Join(",", values) : null;
            return new EventsRequest(
                request.Method,
                Uri.UnescapeDataString(segments[4]),
                segments.Length == 7 ? Uri.UnescapeDataString(segments[6]) : null,
                ifMatch,
                QueryHelpers.ParseQuery(request.RequestUri.Query));
        }
    }
}

public enum GoogleFault
{
    // 429 with reason rateLimitExceeded.
    RateLimited,
    RateLimitExceeded,
    UserRateLimitExceeded,
    QuotaExceeded,
    Unauthorized,
    Unavailable,

    // No answer until the caller gives up.
    Timeout,
}

public enum CancelledEventUpdate
{
    Revives,
    NotFound,
}

internal sealed record FakeViolation(CalendarRequest Request, string Rule);

// An event as the fake holds it, read for a test's assertions. Json is the resource as Google would return it.
internal sealed record FakeEvent(
    string CalendarId,
    string Id,
    string ETag,
    string Status,
    string? Title,
    GoogleEventTime? Start,
    GoogleEventTime? End,
    string? Location,
    string? Description,
    string? Transparency,
    string? Visibility,
    bool? RemindersUseDefault,
    int ReminderOverrides,
    string? SourceUrl,
    string? EventType,
    IReadOnlyDictionary<string, string> Tags,
    DateTimeOffset Updated,
    string Json)
{
    public bool IsCancelled => Status == "cancelled";

    public static FakeEvent From(string calendarId, JsonObject resource)
    {
        var tags = resource["extendedProperties"]?["private"] is JsonObject properties
            ? properties.ToDictionary(property => property.Key, property => (string)property.Value!, StringComparer.Ordinal)
            : [];
        return new FakeEvent(
            calendarId,
            (string)resource["id"]!,
            (string)resource["etag"]!,
            (string)resource["status"]!,
            (string?)resource["summary"],
            EventTime(resource["start"]),
            EventTime(resource["end"]),
            (string?)resource["location"],
            (string?)resource["description"],
            (string?)resource["transparency"],
            (string?)resource["visibility"],
            (bool?)resource["reminders"]?["useDefault"],
            (resource["reminders"]?["overrides"] as JsonArray)?.Count ?? 0,
            (string?)resource["source"]?["url"],
            (string?)resource["eventType"],
            tags,
            DateTimeOffset.Parse((string)resource["updated"]!, CultureInfo.InvariantCulture),
            resource.ToJsonString());
    }

    private static GoogleEventTime? EventTime(JsonNode? time)
    {
        if ((string?)time?["date"] is { } date)
        {
            return GoogleEventTime.OnDate(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return (string?)time?["dateTime"] is { } dateTime
            ? GoogleEventTime.At(DateTimeOffset.Parse(dateTime, CultureInfo.InvariantCulture).UtcDateTime)
            : null;
    }
}
