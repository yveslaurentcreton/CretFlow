using System.Collections.Frozen;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace CretFlow.Connectors.Google.Events;

// CretFlow's own events on a Google calendar, through the Calendar API. Every write carries sendUpdates=none and no
// attendees (REQ-035), every update If-Match (REQ-041). The access token travels in the Authorization header only.
// Reading an answer never throws; an argument that breaks Google's rules is refused before anything is sent. Writes are
// not paced here: the caller passes GoogleWritePacer first.
public interface IGoogleCalendarEventsClient
{
    // events.insert with the body's own id: Written, AlreadyExists, or a failure.
    Task<GoogleEventAnswer> InsertAsync(string accessToken, string calendarId, GoogleEventBody body, CancellationToken cancellationToken);

    // events.get: Found, cancelled events included, NotFound, or a failure.
    Task<GoogleEventAnswer> GetAsync(string accessToken, string calendarId, string eventId, CancellationToken cancellationToken);

    // events.update of the whole event, if its etag is still the given one: Written, PreconditionFailed, NotFound, or a
    // failure.
    Task<GoogleEventAnswer> UpdateAsync(string accessToken, string calendarId, string eventId, GoogleEventBody body, string etag, CancellationToken cancellationToken);

    // events.delete: Deleted, NotFound, Gone, or a failure.
    Task<GoogleEventAnswer> DeleteAsync(string accessToken, string calendarId, string eventId, CancellationToken cancellationToken);

    // One page of events.list for one private property ("key=value", such as MirrorTags.FlowFilter), cancelled events
    // included, recurring events as single occurrences, between the two times as Google bounds them (an event ending at
    // timeMin or starting at timeMax is left out): GoogleEventPage, NotFound for a calendar that is gone, or a failure.
    Task<GoogleEventAnswer> ListTaggedAsync(string accessToken, string calendarId, string privateProperty, DateTime timeMinUtc, DateTime timeMaxUtc, string? pageToken, CancellationToken cancellationToken);
}

// The host writes no request lines for this client: a primary calendar's id is the owner's address, and it is in the
// path. The client writes its own line for every answer that is not a success, with CretFlow's own event id, Google's
// status and reason and the answer: never the calendar id, the query, a token or what the event holds.
public sealed partial class GoogleCalendarEventsClient(HttpClient httpClient, TimeProvider timeProvider, ILogger<GoogleCalendarEventsClient> logger)
    : IGoogleCalendarEventsClient
{
    // Set on every request of this client. The host's resilience handler retries such a request after a 5xx or a
    // timeout whatever its method, since each write is idempotent by design (own id, If-Match, a delete that answers
    // 404 or 410 is done), and never after a 4xx, so a throttling answer reaches the caller.
    public static readonly HttpRequestOptionsKey<bool> Repeatable = new("CretFlow.Google.Events.Repeatable");

    private const int PageSize = 250;
    private const int MaximumIdLength = 1024;
    private const int MaximumPageTokenLength = 4096;

    private static readonly FrozenSet<string> RateLimitReasons = FrozenSet.Create(StringComparer.Ordinal, "rateLimitExceeded", "userRateLimitExceeded");

    private readonly HttpClient _httpClient = httpClient;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<GoogleCalendarEventsClient> _logger = logger;

    public async Task<GoogleEventAnswer> InsertAsync(string accessToken, string calendarId, GoogleEventBody body, CancellationToken cancellationToken)
    {
        using var content = Json(body, includeId: true);
        var answer = await SendAsync(Operation.Insert, $"{EventsPath(calendarId)}?sendUpdates=none", accessToken, content, etag: null, cancellationToken);
        return Logged(Operation.Insert, body.Id, answer, answer.Failure ?? Written(answer.Body));
    }

    public async Task<GoogleEventAnswer> GetAsync(string accessToken, string calendarId, string eventId, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(Operation.Get, EventPath(calendarId, eventId), accessToken, content: null, etag: null, cancellationToken);
        return Logged(Operation.Get, eventId, answer, answer.Failure ?? (Event(answer.Body) is { } found ? new GoogleEventAnswer.Found(found) : Unreadable()));
    }

    public async Task<GoogleEventAnswer> UpdateAsync(string accessToken, string calendarId, string eventId, GoogleEventBody body, string etag, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        using var content = Json(body, includeId: false);
        var answer = await SendAsync(Operation.Update, $"{EventPath(calendarId, eventId)}?sendUpdates=none", accessToken, content, etag, cancellationToken);
        return Logged(Operation.Update, eventId, answer, answer.Failure ?? Written(answer.Body));
    }

    public async Task<GoogleEventAnswer> DeleteAsync(string accessToken, string calendarId, string eventId, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(Operation.Delete, $"{EventPath(calendarId, eventId)}?sendUpdates=none", accessToken, content: null, etag: null, cancellationToken);
        return Logged(Operation.Delete, eventId, answer, answer.Failure ?? new GoogleEventAnswer.Deleted());
    }

    public async Task<GoogleEventAnswer> ListTaggedAsync(
        string accessToken,
        string calendarId,
        string privateProperty,
        DateTime timeMinUtc,
        DateTime timeMaxUtc,
        string? pageToken,
        CancellationToken cancellationToken)
    {
        if (privateProperty.IndexOf('=', StringComparison.Ordinal) is <= 0)
        {
            throw new ArgumentException("The property is \"key=value\".", nameof(privateProperty));
        }

        var path = new StringBuilder(EventsPath(calendarId))
            .Append("?privateExtendedProperty=").Append(Uri.EscapeDataString(privateProperty))
            .Append("&showDeleted=true&singleEvents=true")
            .Append("&timeMin=").Append(Uri.EscapeDataString(Rfc3339(WholeSecondDown(timeMinUtc), nameof(timeMinUtc))))
            .Append("&timeMax=").Append(Uri.EscapeDataString(Rfc3339(WholeSecondUp(timeMaxUtc), nameof(timeMaxUtc))))
            .Append(CultureInfo.InvariantCulture, $"&maxResults={PageSize}");
        if (pageToken is not null)
        {
            path.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
        }

        var answer = await SendAsync(Operation.List, path.ToString(), accessToken, content: null, etag: null, cancellationToken);
        return Logged(Operation.List, eventId: null, answer, answer.Failure ?? Page(answer.Body));
    }

    private async Task<Answer> SendAsync(Operation operation, string path, string accessToken, HttpContent? content, string? etag, CancellationToken cancellationToken)
    {
        var method = operation switch
        {
            Operation.Insert => HttpMethod.Post,
            Operation.Get or Operation.List => HttpMethod.Get,
            Operation.Update => HttpMethod.Put,
            Operation.Delete => HttpMethod.Delete,
            _ => throw new System.Diagnostics.UnreachableException(),
        };
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Options.Set(Repeatable, true);
        if (etag is not null && !request.Headers.TryAddWithoutValidation("If-Match", etag))
        {
            throw new ArgumentException("The etag is not a header value.", nameof(etag));
        }

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                // A delete answers 204 without a body; whatever came with a success, the event is deleted.
                return operation == Operation.Delete
                    ? new Answer(default, status, Reason: null, Failure: null)
                    : ParseObject(body) is { } parsed ? new Answer(parsed, status, Reason: null, Failure: null) : new Answer(default, status, Reason: null, Unreadable());
            }

            var reasons = ErrorReasons(body);
            return new Answer(default, status, reasons.Count > 0 ? reasons[0] : null, Failure(status, reasons, RetryAfter(response.Headers.RetryAfter), operation));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Only the type: an exception's message is not guaranteed to leave the request out.
            return new Answer(default, Status: null, Reason: null, new GoogleEventAnswer.Unavailable($"no answer ({exception.GetType().Name})"));
        }
    }

    private GoogleEventAnswer Logged(Operation operation, string? eventId, Answer answer, GoogleEventAnswer result)
    {
        if (result is not (GoogleEventAnswer.Written or GoogleEventAnswer.Found or GoogleEventAnswer.Deleted or GoogleEventPage))
        {
            var name = operation switch
            {
                Operation.Insert => "insert",
                Operation.Get => "get",
                Operation.List => "list",
                Operation.Update => "update",
                _ => "delete",
            };
            var outcome = result is GoogleEventAnswer.Unavailable unavailable ? $"Unavailable ({unavailable.Cause})" : result.GetType().Name;
            LogNotCarriedOut(_logger, name, eventId ?? "-", answer.Status, answer.Reason ?? "-", outcome);
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google Calendar events {Operation} of event {EventId} was not carried out: status {Status}, reason {Reason}, answer {Answer}")]
    private static partial void LogNotCarriedOut(ILogger logger, string operation, string eventId, int? status, string reason, string answer);

    private static GoogleEventAnswer Failure(int status, List<string> reasons, TimeSpan? retryAfter, Operation operation) => status switch
    {
        401 => new GoogleEventAnswer.Unauthorized(),
        403 when reasons.Any(RateLimitReasons.Contains) => new GoogleEventAnswer.RateLimited(retryAfter),
        403 when reasons.Contains("quotaExceeded") => new GoogleEventAnswer.QuotaExceeded(),
        404 => new GoogleEventAnswer.NotFound(),
        409 when operation == Operation.Insert => new GoogleEventAnswer.AlreadyExists(),
        410 => new GoogleEventAnswer.Gone(),
        412 => new GoogleEventAnswer.PreconditionFailed(),
        429 => new GoogleEventAnswer.RateLimited(retryAfter),
        408 => new GoogleEventAnswer.Unavailable("HTTP 408"),
        >= 400 and < 500 => new GoogleEventAnswer.Refused(status, reasons.Count > 0 ? reasons[0] : null),
        _ => new GoogleEventAnswer.Unavailable($"HTTP {status}"),
    };

    private TimeSpan? RetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        var wait = retryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - _timeProvider.GetUtcNow(),
            _ => (TimeSpan?)null,
        };
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private static StringContent Json(GoogleEventBody body, bool includeId)
    {
        if (body.Start.IsAllDay != body.End.IsAllDay)
        {
            throw new ArgumentException("Start and end are both times or both dates.", nameof(body));
        }

        var tags = new JsonObject();
        foreach (var (key, value) in body.Tags)
        {
            tags[key] = value;
        }

        var resource = new JsonObject();
        if (includeId)
        {
            resource["id"] = body.Id;
        }

        resource["summary"] = body.Title;
        resource["start"] = Time(body.Start);
        resource["end"] = Time(body.End);
        resource["transparency"] = body.Transparency == GoogleTransparency.Transparent ? "transparent" : "opaque";
        resource["visibility"] = body.Visibility switch
        {
            GoogleVisibility.Public => "public",
            GoogleVisibility.Private => "private",
            _ => "default",
        };
        if (body.Location is not null)
        {
            resource["location"] = body.Location;
        }

        if (body.Description is not null)
        {
            resource["description"] = body.Description;
        }

        if (body.SourceUrl is not null)
        {
            resource["source"] = new JsonObject { ["url"] = body.SourceUrl.AbsoluteUri };
        }

        resource["reminders"] = body.Reminders == GoogleEventReminders.CalendarDefault
            ? new JsonObject { ["useDefault"] = true }
            : new JsonObject { ["useDefault"] = false, ["overrides"] = new JsonArray() };
        resource["extendedProperties"] = new JsonObject { ["private"] = tags };
        resource["eventType"] = "default";
        resource["status"] = "confirmed";
        return new StringContent(resource.ToJsonString(), Encoding.UTF8, "application/json");
    }

    private static JsonObject Time(GoogleEventTime time) => time.Date is { } date
        ? new JsonObject { ["date"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }
        : new JsonObject { ["dateTime"] = Rfc3339(time.DateTimeUtc!.Value, nameof(time)) };

    private static string Rfc3339(DateTime value, string name) => value.Kind == DateTimeKind.Local
        ? throw new ArgumentException("The time is in UTC.", name)
        : value.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture);

    // The bounds are written in whole seconds, rounded outwards so that the window is never narrower than asked.
    private static DateTime WholeSecondDown(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));

    private static DateTime WholeSecondUp(DateTime value) =>
        value.Ticks % TimeSpan.TicksPerSecond == 0 || value > DateTime.MaxValue.AddSeconds(-1) ? value : WholeSecondDown(value).AddSeconds(1);

    private static string EventsPath(string calendarId)
    {
        ArgumentException.ThrowIfNullOrEmpty(calendarId);
        return $"calendar/v3/calendars/{Uri.EscapeDataString(calendarId)}/events";
    }

    private static string EventPath(string calendarId, string eventId)
    {
        ArgumentException.ThrowIfNullOrEmpty(eventId);
        return $"{EventsPath(calendarId)}/{Uri.EscapeDataString(eventId)}";
    }

    private static GoogleEventAnswer Written(JsonElement body) => Event(body) is { } written ? new GoogleEventAnswer.Written(written) : Unreadable();

    private static GoogleEventAnswer Page(JsonElement body)
    {
        var events = new List<GoogleEvent>();
        if (body.TryGetProperty("items", out var items))
        {
            if (items.ValueKind != JsonValueKind.Array)
            {
                return Unreadable();
            }

            // One unreadable event spoils the page: a mirror left out of a listing would look purged and be written again.
            foreach (var item in items.EnumerateArray())
            {
                if (Event(item) is not { } listed)
                {
                    return Unreadable();
                }

                events.Add(listed);
            }
        }

        var nextPageToken = String(body, "nextPageToken");
        return nextPageToken is { Length: > MaximumPageTokenLength } ? Unreadable() : new GoogleEventPage(events, nextPageToken);
    }

    // Google guarantees only the id of a deleted event in a list with showDeleted: a cancelled event needs nothing else,
    // any other event needs its etag too. A member that is present must be readable.
    private static GoogleEvent? Event(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || String(item, "id") is not { Length: <= MaximumIdLength } id)
        {
            return null;
        }

        var status = String(item, "status") switch
        {
            "cancelled" => GoogleEventStatus.Cancelled,
            "tentative" => GoogleEventStatus.Tentative,
            _ => GoogleEventStatus.Confirmed,
        };
        var etag = String(item, "etag");
        if (etag is { Length: > MaximumIdLength }
            || (etag is null && (status != GoogleEventStatus.Cancelled || item.TryGetProperty("etag", out _)))
            || !TryTime(item, "start", out var start)
            || !TryTime(item, "end", out var end))
        {
            return null;
        }

        var updated = String(item, "updated") is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value.UtcDateTime : (DateTime?)null;
        return new GoogleEvent(id, etag, status, updated, start, end, PrivateProperties(item));
    }

    // Absent is null; present and unreadable makes the event unreadable. A dateTime (and updated) without an offset is
    // read as UTC, never in the machine's time zone.
    private static bool TryTime(JsonElement item, string name, out GoogleEventTime? time)
    {
        time = null;
        if (!item.TryGetProperty(name, out var value))
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (String(value, "date") is { } date)
        {
            var isDate = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day);
            time = isDate ? GoogleEventTime.OnDate(day) : null;
            return isDate;
        }

        if (String(value, "dateTime") is { } dateTime)
        {
            var isTime = DateTimeOffset.TryParse(dateTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment);
            time = isTime ? GoogleEventTime.At(moment.UtcDateTime) : null;
            return isTime;
        }

        return true;
    }

    private static FrozenDictionary<string, string> PrivateProperties(JsonElement item)
    {
        if (!item.TryGetProperty("extendedProperties", out var properties)
            || properties.ValueKind != JsonValueKind.Object
            || !properties.TryGetProperty("private", out var tags)
            || tags.ValueKind != JsonValueKind.Object)
        {
            return FrozenDictionary<string, string>.Empty;
        }

        return tags.EnumerateObject()
            .Where(tag => tag.Value.ValueKind == JsonValueKind.String)
            .DistinctBy(tag => tag.Name, StringComparer.Ordinal)
            .ToFrozenDictionary(tag => tag.Name, tag => tag.Value.GetString()!, StringComparer.Ordinal);
    }

    // Google's error body: {"error": {"code": 403, "errors": [{"reason": "..."}], ...}}. Only plain reasons are kept.
    private static List<string> ErrorReasons(string body)
    {
        if (ParseObject(body) is not { } root
            || !root.TryGetProperty("error", out var error)
            || error.ValueKind != JsonValueKind.Object
            || !error.TryGetProperty("errors", out var errors)
            || errors.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. errors.EnumerateArray()
            .Select(entry => entry.ValueKind == JsonValueKind.Object ? String(entry, "reason") : null)
            .OfType<string>()
            .Where(reason => reason.Length <= 100 && reason.All(char.IsAsciiLetter))];
    }

    private static JsonElement? ParseObject(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static GoogleEventAnswer.Unavailable Unreadable() => new("an unreadable answer");

    private enum Operation
    {
        Insert,
        Get,
        List,
        Update,
        Delete,
    }

    private readonly record struct Answer(JsonElement Body, int? Status, string? Reason, GoogleEventAnswer? Failure);
}
