using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace CretFlow.Api.Tests;

// Google's Calendar API in memory, behind the Calendar API client of the application: calendars with access roles,
// the calendar list with minAccessRole and pages, calendars.insert, calendars.get and calendarList.get, with 404 for a
// calendar it deleted. It answers 401 to an access token it does not accept. Answers can be scripted ahead, and a test
// can act after an insert is stored and before it is answered.
internal sealed class FakeGoogleCalendar
{
    private readonly List<FakeCalendar> _calendars = [];
    private readonly Lock _calendarsLock = new();
    private readonly ConcurrentQueue<CalendarRequest> _requests = new();
    private readonly ConcurrentQueue<(HttpStatusCode StatusCode, string Body)> _script = new();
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

    public void Add(string id, string summary, string accessRole, bool primary = false)
    {
        lock (_calendarsLock)
        {
            _calendars.Add(new FakeCalendar(id, summary, accessRole, primary, Deleted: false));
        }
    }

    public void Delete(string id)
    {
        lock (_calendarsLock)
        {
            var index = _calendars.FindIndex(calendar => calendar.Id == id);
            _calendars[index] = _calendars[index] with { Deleted = true };
        }
    }

    public void AnswerNext(HttpStatusCode statusCode, string body) => _script.Enqueue((statusCode, body));

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var authorization = request.Headers.Authorization;
        _requests.Enqueue(new CalendarRequest(request.Method, request.RequestUri!, authorization?.ToString(), body));
        if (_script.TryDequeue(out var scripted))
        {
            return new HttpResponseMessage(scripted.StatusCode) { Content = new StringContent(scripted.Body) };
        }

        if (authorization is not { Scheme: "Bearer", Parameter: { } token } || AcceptsToken?.Invoke(token) == false)
        {
            return Error(HttpStatusCode.Unauthorized, "authError");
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
        var calendar = new FakeCalendar($"created-{Interlocked.Increment(ref _counter)}@group.calendar.example", summary, "owner", Primary: false, Deleted: false);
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
}

internal sealed record FakeCalendar(string Id, string Summary, string AccessRole, bool Primary, bool Deleted);

internal sealed record CalendarRequest(HttpMethod Method, Uri Address, string? Authorization, string? Body);
