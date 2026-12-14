using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.Logging;

namespace CretFlow.Connectors.Google;

// Where the Calendar API is: the host registers its HTTP client under this name with this base address, beside its
// other provider clients.
public static class GoogleCalendarApi
{
    public const string Host = "www.googleapis.com";
    public const string HttpClientName = "CretFlow." + Host;

    public static Uri BaseAddress { get; } = new($"https://{Host}/");
}

// The calendars of a Google connection, through the Calendar API. The access token travels in the Authorization header
// only. Reading an answer never throws: an unreadable or unexpected answer is Unavailable, and no answer carries what
// Google sent.
public interface IGoogleCalendarListClient
{
    // The calendars the account owns (calendarList.list with minAccessRole=owner, every page): Calendars, or a failure.
    Task<GoogleCalendarAnswer> ListOwnedCalendarsAsync(string accessToken, CancellationToken cancellationToken);

    // calendars.insert under calendar.app.created: Calendar, or a failure. The request is sent once; when no answer
    // came, Google may still have created the calendar.
    Task<GoogleCalendarAnswer> CreateCalendarAsync(string accessToken, string name, CancellationToken cancellationToken);

    // One calendar, with the method its calendar access allows: calendars.get under created, calendarList.get under
    // owned. Calendar, NotFound, or a failure.
    Task<GoogleCalendarAnswer> GetCalendarAsync(string accessToken, string calendarId, CalendarAccess calendarAccess, CancellationToken cancellationToken);
}

// TimeZone is the calendar's IANA time zone as Google gives it (such as Europe/Brussels); null when it gave none.
public sealed record GoogleCalendar(string Id, string Name, bool Primary, string? TimeZone = null);

public abstract record GoogleCalendarAnswer
{
    private GoogleCalendarAnswer()
    {
    }

    public sealed record Calendars(IReadOnlyList<GoogleCalendar> Items) : GoogleCalendarAnswer;

    public sealed record Calendar(GoogleCalendar Item) : GoogleCalendarAnswer;

    public sealed record NotFound : GoogleCalendarAnswer;

    // Google refused the access token (401) or the permission (403 other than a rate limit, or another 4xx).
    // Reason is Google's error reason, such as insufficientPermissions, when it gave one.
    public sealed record Refused(int StatusCode, string? Reason) : GoogleCalendarAnswer;

    // A timeout, a connection failure, 408, 429, 5xx, a rate limit, or an answer CretFlow could not read. RateLimited
    // is true only for Google's refusal for a rate limit (429, or 403 with a rate-limit reason): an answer that carried
    // out nothing.
    public sealed record Unavailable(string Cause, bool RateLimited = false) : GoogleCalendarAnswer;
}

// The host writes no request lines for this client: a primary calendar's id is the owner's address, and it is in the
// path. The client writes its own Warning line for every answer that is not a success, with the operation, Google's
// status and reason and the answer: never the calendar id, the query, a token or a calendar's name.
public sealed partial class GoogleCalendarListClient(HttpClient httpClient, ILogger<GoogleCalendarListClient> logger) : IGoogleCalendarListClient
{
    // Far more calendars than anyone owns; a list that goes on longer is not believed.
    private const int MaximumPages = 50;
    private const int MaximumNameLength = 1024;

    private static readonly HashSet<string> RateLimitReasons = new(StringComparer.Ordinal) { "rateLimitExceeded", "userRateLimitExceeded" };

    private readonly HttpClient _httpClient = httpClient;
    private readonly ILogger<GoogleCalendarListClient> _logger = logger;

    public async Task<GoogleCalendarAnswer> ListOwnedCalendarsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var calendars = new List<GoogleCalendar>();
        string? pageToken = null;
        for (var page = 0; page < MaximumPages; page++)
        {
            var path = "calendar/v3/users/me/calendarList?minAccessRole=owner&showHidden=true";
            if (pageToken is not null)
            {
                path += $"&pageToken={Uri.EscapeDataString(pageToken)}";
            }

            var answer = await SendAsync(Operation.List, HttpMethod.Get, path, accessToken, content: null, cancellationToken);
            if (answer.Failure is { } failure)
            {
                return failure;
            }

            if (answer.Body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                // Google filters by minAccessRole; CretFlow checks the role as well, so a shared calendar never shows.
                calendars.AddRange(items.EnumerateArray().Where(IsOwnedAndPresent).Select(Calendar).OfType<GoogleCalendar>());
            }

            pageToken = String(answer.Body, "nextPageToken");
            if (pageToken is null)
            {
                return new GoogleCalendarAnswer.Calendars(calendars);
            }
        }

        return new GoogleCalendarAnswer.Unavailable("the calendar list has too many pages");
    }

    public async Task<GoogleCalendarAnswer> CreateCalendarAsync(string accessToken, string name, CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, string> { ["summary"] = name }), Encoding.UTF8, "application/json");
        var answer = await SendAsync(Operation.Create, HttpMethod.Post, "calendar/v3/calendars", accessToken, content, cancellationToken);
        return answer.Failure ?? CalendarAnswer(answer.Body);
    }

    public async Task<GoogleCalendarAnswer> GetCalendarAsync(string accessToken, string calendarId, CalendarAccess calendarAccess, CancellationToken cancellationToken)
    {
        var path = calendarAccess switch
        {
            CalendarAccess.Created => $"calendar/v3/calendars/{Uri.EscapeDataString(calendarId)}",
            CalendarAccess.Owned => $"calendar/v3/users/me/calendarList/{Uri.EscapeDataString(calendarId)}",
            _ => throw new System.Diagnostics.UnreachableException(),
        };
        var answer = await SendAsync(Operation.Get, HttpMethod.Get, path, accessToken, content: null, cancellationToken, notFoundIsAnAnswer: true);
        return answer.Failure ?? CalendarAnswer(answer.Body);
    }

    private async Task<Answer> SendAsync(
        Operation operation,
        HttpMethod method,
        string path,
        string accessToken,
        HttpContent? content,
        CancellationToken cancellationToken,
        bool notFoundIsAnAnswer = false)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                return ParseObject(body) is { } parsed ? new Answer(parsed, Failure: null) : Failed(operation, status, reason: null, new GoogleCalendarAnswer.Unavailable("an unreadable answer"));
            }

            var reason = ErrorReason(body);
            return Failed(operation, status, reason, Failure(status, reason, notFoundIsAnAnswer));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Only the type: an exception's message is not guaranteed to leave the request out.
            return Failed(operation, status: null, reason: null, new GoogleCalendarAnswer.Unavailable($"no answer ({exception.GetType().Name})"));
        }
    }

    // A calendar that is gone is an answer of its own, not a failure: a get's 404 writes no line.
    private Answer Failed(Operation operation, int? status, string? reason, GoogleCalendarAnswer failure)
    {
        if (failure is not GoogleCalendarAnswer.NotFound)
        {
            var name = operation switch
            {
                Operation.List => "list",
                Operation.Create => "insert",
                _ => "get",
            };
            var answer = failure switch
            {
                GoogleCalendarAnswer.Unavailable unavailable => $"Unavailable ({unavailable.Cause})",
                GoogleCalendarAnswer.Refused => "Refused",
                _ => failure.GetType().Name,
            };
            LogNotCarriedOut(_logger, name, status, reason ?? "-", answer);
        }

        return new Answer(default, failure);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Google Calendar calendars {Operation} was not carried out: status {Status}, reason {Reason}, answer {Answer}")]
    private static partial void LogNotCarriedOut(ILogger logger, string operation, int? status, string reason, string answer);

    private static GoogleCalendarAnswer Failure(int status, string? reason, bool notFoundIsAnAnswer)
    {
        return status switch
        {
            404 when notFoundIsAnAnswer => new GoogleCalendarAnswer.NotFound(),
            429 => new GoogleCalendarAnswer.Unavailable($"HTTP {status}", RateLimited: true),
            408 or >= 500 => new GoogleCalendarAnswer.Unavailable($"HTTP {status}"),
            403 when reason is not null && RateLimitReasons.Contains(reason) => new GoogleCalendarAnswer.Unavailable($"HTTP {status} {reason}", RateLimited: true),
            >= 400 and < 500 => new GoogleCalendarAnswer.Refused(status, reason),
            _ => new GoogleCalendarAnswer.Unavailable($"HTTP {status}"),
        };
    }

    private static GoogleCalendarAnswer CalendarAnswer(JsonElement body) =>
        Calendar(body) is { } calendar ? new GoogleCalendarAnswer.Calendar(calendar) : new GoogleCalendarAnswer.Unavailable("an answer without a calendar");

    private static bool IsOwnedAndPresent(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object
        && String(item, "accessRole") == "owner"
        && !(item.TryGetProperty("deleted", out var deleted) && deleted.ValueKind == JsonValueKind.True);

    private static GoogleCalendar? Calendar(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || String(item, "id") is not { Length: <= MaximumNameLength } id)
        {
            return null;
        }

        var name = String(item, "summary") is { Length: <= MaximumNameLength } summary ? summary : id;
        var primary = item.TryGetProperty("primary", out var flag) && flag.ValueKind == JsonValueKind.True;
        var timeZone = String(item, "timeZone") is { Length: <= MaximumNameLength } zone ? zone : null;
        return new GoogleCalendar(id, name, primary, timeZone);
    }

    // Google's error body: {"error": {"code": 403, "errors": [{"reason": "..."}], ...}}.
    private static string? ErrorReason(string body)
    {
        if (ParseObject(body) is not { } root
            || !root.TryGetProperty("error", out var error)
            || error.ValueKind != JsonValueKind.Object
            || !error.TryGetProperty("errors", out var errors)
            || errors.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return errors.EnumerateArray().Select(entry => entry.ValueKind == JsonValueKind.Object ? String(entry, "reason") : null).FirstOrDefault(reason => reason is { Length: <= 100 } && reason.All(char.IsAsciiLetter));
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

    private enum Operation
    {
        List,
        Create,
        Get,
    }

    private readonly record struct Answer(JsonElement Body, GoogleCalendarAnswer? Failure);
}
