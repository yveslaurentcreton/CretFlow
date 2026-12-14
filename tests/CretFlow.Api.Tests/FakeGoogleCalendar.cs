using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace CretFlow.Api.Tests;

// Google's Calendar API in memory, behind the Calendar API client of the application: calendars with access roles,
// the calendar list with minAccessRole and pages, calendars.insert, calendars.get and calendarList.get, with 404 for a
// calendar it deleted, and the events of each calendar (FakeGoogleCalendarEvents.cs). It answers 401 to an access token
// it does not accept. Answers and faults can be scripted ahead, and a test can act after a calendar insert is stored and
// before it is answered.
internal sealed partial class FakeGoogleCalendar
{
    private readonly List<FakeCalendar> _calendars = [];
    private readonly Lock _calendarsLock = new();
    private readonly ConcurrentQueue<CalendarRequest> _requests = new();
    private readonly List<ScriptedAnswer> _script = [];
    private readonly Lock _scriptLock = new();
    private int _counter;

    // Null accepts any access token; a test passes the token endpoint fake's issued values.
    public Func<string, bool>? AcceptsToken { get; set; }

    public int PageSize { get; set; } = 100;

    // Runs after an insert is stored and before it is answered, as another writer would act in between.
    public Func<Task>? AfterInsert { get; set; }

    public IReadOnlyList<CalendarRequest> Requests => [.. _requests];

    public IReadOnlyList<FakeCalendar> Calendars
    {
        get
        {
            lock (_calendarsLock)
            {
                return [.. _calendars];
            }
        }
    }

    public HttpMessageHandler CreateHandler() => new Handler(this);

    // A calendar in the given IANA time zone, UTC unless the test names one; the fake reads all-day dates in UTC
    // whatever the zone.
    public void Add(string id, string summary, string accessRole, bool primary = false, string timeZone = "UTC")
    {
        lock (_calendarsLock)
        {
            _calendars.Add(new FakeCalendar(id, summary, accessRole, primary, Deleted: false, timeZone));
        }
    }

    // The calendar deleted in Google: calendars.get, calendarList.get and every events call on it answer 404.
    public void Delete(string id)
    {
        lock (_calendarsLock)
        {
            var index = _calendars.FindIndex(calendar => calendar.Id == id);
            _calendars[index] = _calendars[index] with { Deleted = true };
        }
    }

    // The next request, whatever it is, gets this answer.
    public void AnswerNext(HttpStatusCode statusCode, string body) => Script(new ScriptedAnswer(_ => true, statusCode, body, RetryAfter: null, Hang: false));

    private void Script(ScriptedAnswer answer)
    {
        lock (_scriptLock)
        {
            _script.Add(answer);
        }
    }

    // Whether the fake will leave this request without an answer (a scripted Timeout), so that a test can give only
    // that request a short attempt timeout.
    public bool HangsNext(HttpRequestMessage request)
    {
        lock (_scriptLock)
        {
            return _script.Find(answer => answer.AppliesTo(request))?.Hang == true;
        }
    }

    private ScriptedAnswer? NextScripted(HttpRequestMessage request)
    {
        lock (_scriptLock)
        {
            var index = _script.FindIndex(answer => answer.AppliesTo(request));
            if (index < 0)
            {
                return null;
            }

            var answer = _script[index];
            _script.RemoveAt(index);
            return answer;
        }
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var authorization = request.Headers.Authorization;
        var ifMatch = request.Headers.TryGetValues("If-Match", out var values) ? string.Join(",", values) : null;
        var recorded = new CalendarRequest(request.Method, request.RequestUri!, authorization?.ToString(), body, ifMatch);
        _requests.Enqueue(recorded);
        var eventsRequest = EventsRequest.From(request);
        if (eventsRequest is not null && RefusedWrite(eventsRequest, recorded) is { } refused)
        {
            return refused;
        }

        if (NextScripted(request) is { } scripted)
        {
            return await ScriptedAsync(scripted, cancellationToken);
        }

        if (authorization is not { Scheme: "Bearer", Parameter: { } token } || AcceptsToken?.Invoke(token) == false)
        {
            return Error(HttpStatusCode.Unauthorized, "authError");
        }

        if (eventsRequest is not null)
        {
            return AnswerEvents(eventsRequest, body);
        }

        var path = request.RequestUri!.AbsolutePath;
        const string ListPath = "/calendar/v3/users/me/calendarList";
        const string CalendarsPath = "/calendar/v3/calendars";
        if (request.Method == HttpMethod.Get && path == ListPath)
        {
            return List(QueryHelpers.ParseQuery(request.RequestUri.Query));
        }

        if (request.Method == HttpMethod.Post && path == CalendarsPath)
        {
            return await InsertAsync(body);
        }

        if (request.Method == HttpMethod.Get && (path.StartsWith(ListPath + "/", StringComparison.Ordinal) || path.StartsWith(CalendarsPath + "/", StringComparison.Ordinal)))
        {
            var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
            return Find(id) is { } calendar ? Ok(Resource(calendar)) : Error(HttpStatusCode.NotFound, "notFound");
        }

        return Error(HttpStatusCode.NotFound, "notFound");
    }

    private static async Task<HttpResponseMessage> ScriptedAsync(ScriptedAnswer scripted, CancellationToken cancellationToken)
    {
        if (scripted.Hang)
        {
            // No answer until the caller gives up, as a request that times out.
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        var response = new HttpResponseMessage(scripted.StatusCode) { Content = new StringContent(scripted.Body) };
        if (scripted.RetryAfter is { } retryAfter)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
        }

        return response;
    }

    private HttpResponseMessage List(Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query)
    {
        var ownersOnly = query.TryGetValue("minAccessRole", out var role) && role == "owner";
        var start = query.TryGetValue("pageToken", out var pageToken) ? int.Parse(pageToken.ToString()["page-".Length..], System.Globalization.CultureInfo.InvariantCulture) : 0;
        var listed = Calendars.Where(calendar => !calendar.Deleted && (!ownersOnly || calendar.AccessRole == "owner")).ToList();
        var page = listed.Skip(start).Take(PageSize).Select(Resource).ToList();
        var answer = new Dictionary<string, object> { ["kind"] = "calendar#calendarList", ["items"] = page };
        if (start + PageSize < listed.Count)
        {
            answer["nextPageToken"] = $"page-{start + PageSize}";
        }

        return Ok(answer);
    }

    private async Task<HttpResponseMessage> InsertAsync(string? body)
    {
        var summary = System.Text.Json.JsonDocument.Parse(body!).RootElement.GetProperty("summary").GetString()!;
        var calendar = new FakeCalendar($"created-{Interlocked.Increment(ref _counter)}@group.calendar.example", summary, "owner", Primary: false, Deleted: false, TimeZone: "UTC");
        lock (_calendarsLock)
        {
            _calendars.Add(calendar);
        }

        if (AfterInsert is { } afterInsert)
        {
            await afterInsert();
        }

        return Ok(Resource(calendar));
    }

    private FakeCalendar? Find(string id) => Calendars.FirstOrDefault(calendar => calendar.Id == id && !calendar.Deleted);

    private static Dictionary<string, object> Resource(FakeCalendar calendar)
    {
        var resource = new Dictionary<string, object>
        {
            ["kind"] = "calendar#calendarListEntry",
            ["id"] = calendar.Id,
            ["summary"] = calendar.Summary,
            ["accessRole"] = calendar.AccessRole,
            ["timeZone"] = calendar.TimeZone,
        };
        if (calendar.Primary)
        {
            resource["primary"] = true;
        }

        return resource;
    }

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    private static HttpResponseMessage Error(HttpStatusCode statusCode, string reason) => new(statusCode)
    {
        Content = JsonContent.Create(new { error = new { code = (int)statusCode, message = reason, errors = new[] { new { reason } } } }),
    };

    // The HTTP client factory disposes its handlers; each one is a new wrapper around the same fake.
    private sealed class Handler(FakeGoogleCalendar calendar) : HttpMessageHandler
    {
        private readonly FakeGoogleCalendar _calendar = calendar;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _calendar.AnswerAsync(request, cancellationToken);
    }

    private sealed record ScriptedAnswer(Func<HttpRequestMessage, bool> AppliesTo, HttpStatusCode StatusCode, string Body, TimeSpan? RetryAfter, bool Hang);
}

internal sealed record FakeCalendar(string Id, string Summary, string AccessRole, bool Primary, bool Deleted, string TimeZone);

internal sealed record CalendarRequest(HttpMethod Method, Uri Address, string? Authorization, string? Body, string? IfMatch = null);
