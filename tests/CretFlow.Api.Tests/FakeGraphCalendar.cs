using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace CretFlow.Api.Tests;

// Microsoft Graph's calendar in memory, behind the Graph client of the application: calendarView/delta in rounds with a
// window, pages and a delta link, then the changes since that link; GET /me/events/{id}; GET /me/events/{id}/instances.
// Mailboxes are chosen by access token (MailboxOfToken; one default mailbox otherwise), and their content is the model
// in FakeGraphMailbox. It is as strict as Graph is said to be and stricter where CretFlow has rules: a request without
// Prefer IdType="ImmutableId" and outlook.timezone="UTC", or with $select, is answered 400 and recorded as rejected.
// Faults are scripted ahead per kind of request. It records every request with its time on Clock, and the highest
// number of requests in flight per mailbox.
internal sealed class FakeGraphCalendar
{
    public const string DefaultMailboxName = "alex@example.com";
    public const string BaseUrl = "https://graph.microsoft.com/v1.0/";

    private const string ImmutableIds = "IdType=\"ImmutableId\"";
    private const string UtcTimes = "outlook.timezone=\"UTC\"";

    private static readonly HashSet<string> DeltaQueryOptions = new(StringComparer.Ordinal) { "startDateTime", "endDateTime", "$deltatoken", "$skiptoken" };

    private readonly Lock _lock = new();
    private readonly Dictionary<string, FakeGraphMailbox> _mailboxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeltaState> _deltaStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResultSet> _results = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _lastDeltaPage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _highestInFlight = new(StringComparer.Ordinal);
    private readonly List<(GraphFault Fault, GraphCall On)> _faults = [];
    private readonly ConcurrentQueue<FakeGraphRequest> _requests = new();
    private int _counter;
    private long _requestNumber;

    public FakeGraphCalendar()
    {
        Mailbox(DefaultMailboxName);
    }

    // The clock the requests are recorded on; a test passes its fake clock.
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    public SeriesShape SeriesShape { get; set; } = SeriesShape.MasterAndStubs;

    // After a change to a whole series, the delta lists the master and, with this switch, its occurrences again
    // (stubs and exceptions under MasterAndStubs; FullOccurrences lists them always, MasterOnly never).
    public bool SeriesChangeListsOccurrences { get; set; }

    // After a deleted series, the delta lists @removed for every occurrence in the window and the master, or with this
    // switch for the master alone (MasterOnly: always the master alone).
    public bool SeriesDeletionRemovesMasterOnly { get; set; }

    // Graph guarantees no order on a delta page: true lists each series master before the other items of a round or of
    // the changes, false (the default) after them.
    public bool SeriesMasterFirst { get; set; }

    // True lists every single event of a round or of the changes as a stub (id, type and times only), as the delta may
    // for an event it reports without its details; a read by id still answers it in full.
    public bool ListsSinglesWithoutDetails { get; set; }

    // Appended as it is to the token of every delta link the fake issues, such as escapes a link may carry; a delta link
    // is then known only when its query ends in exactly these characters, so a client that re-escapes it is answered
    // 400 syncStateNotFound.
    public string DeltaTokenDecoration { get; set; } = "";

    // False as under a grant of Calendars.ReadBasic: no event carries a body.
    public bool SendsBody { get; set; } = true;

    // The page size of a delta read without Prefer: odata.maxpagesize, and of instances without $top.
    public int DefaultPageSize { get; set; } = 10;

    // Null accepts any access token; a test passes the token endpoint fake's issued values.
    public Func<string, bool>? AcceptsToken { get; set; }

    // The mailbox an access token reads; null reads the default mailbox for every token.
    public Func<string, string>? MailboxOfToken { get; set; }

    // Runs while a request is counted in flight, before it is answered: a test holds requests here to see them overlap.
    public Func<FakeGraphRequest, CancellationToken, Task>? WhileInFlight { get; set; }

    public FakeGraphMailbox DefaultMailbox => Mailbox(DefaultMailboxName);

    public IReadOnlyList<FakeGraphRequest> Requests => [.. _requests];

    // The requests answered 400 because they broke a rule of CretFlow's: a missing Prefer value or a $select.
    public IReadOnlyList<FakeGraphRequest> RejectedRequests => [.. _requests.Where(request => request.Rejection is not null)];

    public HttpMessageHandler CreateHandler() => new Handler(this);

    public FakeGraphMailbox Mailbox(string name)
    {
        lock (_lock)
        {
            if (!_mailboxes.TryGetValue(name, out var mailbox))
            {
                mailbox = new FakeGraphMailbox(this, name, _lock);
                _mailboxes.Add(name, mailbox);
            }

            return mailbox;
        }
    }

    public int HighestInFlight(string mailbox = DefaultMailboxName)
    {
        lock (_lock)
        {
            return _highestInFlight.GetValueOrDefault(mailbox);
        }
    }

    // The highest number of requests in flight at once, over every mailbox.
    public int HighestInFlightOverall { get; private set; }

    // The default mailbox's helpers, for the tests that need one mailbox.
    public string Add(string subject, DateTime startUtc, TimeSpan duration, FakeEventDetails? details = null, string? id = null, string calendar = FakeGraphMailbox.DefaultCalendar) =>
        DefaultMailbox.Add(subject, startUtc, duration, details, id, calendar);

    public string AddSeries(string subject, DateTime firstStartUtc, TimeSpan duration, int? count, TimeSpan? interval = null, FakeEventDetails? details = null, string? id = null) =>
        DefaultMailbox.AddSeries(subject, firstStartUtc, duration, count, interval, details, id);

    public static string OccurrenceId(string seriesId, int index) => FakeGraphMailbox.OccurrenceId(seriesId, index);

    public IReadOnlyList<string> OccurrenceIds(string seriesId, DateTime windowStartUtc, DateTime windowEndUtc) => DefaultMailbox.OccurrenceIds(seriesId, windowStartUtc, windowEndUtc);

    public void Move(string id, DateTime newStartUtc) => DefaultMailbox.Move(id, newStartUtc);

    public void Rename(string id, string subject) => DefaultMailbox.Rename(id, subject);

    public void Cancel(string id) => DefaultMailbox.Cancel(id);

    public void Delete(string id) => DefaultMailbox.Delete(id);

    public void Decline(string id) => DefaultMailbox.Decline(id);

    public void SetSensitivity(string id, string sensitivity) => DefaultMailbox.SetSensitivity(id, sensitivity);

    public void Change(string id, Func<FakeEventDetails, FakeEventDetails> change) => DefaultMailbox.Change(id, change);

    public void MoveToFolder(string id) => DefaultMailbox.MoveToFolder(id);

    public void MakeRecurring(string singleId, int count) => DefaultMailbox.MakeRecurring(singleId, count);

    public string SplitSeries(string occurrenceId, Func<FakeEventDetails, FakeEventDetails>? change = null, DateTime? newFirstStartUtc = null) =>
        DefaultMailbox.SplitSeries(occurrenceId, change, newFirstStartUtc);

    // The next request of that kind (or the next times ones) answers with the fault instead. Replay and Duplicate
    // change the next delta page that is answered with success.
    public void FailNext(GraphFault fault, GraphCall on = GraphCall.Any, int times = 1)
    {
        lock (_lock)
        {
            for (var i = 0; i < times; i++)
            {
                _faults.Add((fault, on));
            }
        }
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } parameter } ? parameter : null;
        var mailbox = token is not null && MailboxOfToken is { } mailboxOf ? mailboxOf(token) : DefaultMailboxName;
        var address = request.RequestUri!;
        var preferences = Preferences(request);
        var call = CallOf(address);
        var arrived = Clock.GetUtcNow();
        var requestId = $"00000000-0000-0000-0000-{Interlocked.Increment(ref _requestNumber):000000000000}";
        Enter(mailbox);
        var status = 0;
        string? rejection = null;
        try
        {
            if (WhileInFlight is { } whileInFlight)
            {
                await whileInFlight(new FakeGraphRequest(arrived, mailbox, call, request.Method, address, preferences, 0, null, requestId), cancellationToken);
            }

            rejection = Rejection(request.Method, address, preferences);
            var response = rejection is not null
                ? Error(HttpStatusCode.BadRequest, "ErrorInvalidRequest")
                : await AnswerCheckedAsync(token, mailbox, call, address, preferences, cancellationToken);
            status = (int)response.StatusCode;
            response.Headers.TryAddWithoutValidation("request-id", requestId);
            return response;
        }
        finally
        {
            Leave(mailbox);
            _requests.Enqueue(new FakeGraphRequest(arrived, mailbox, call, request.Method, address, preferences, status, rejection, requestId));
        }
    }

    private async Task<HttpResponseMessage> AnswerCheckedAsync(string? token, string mailbox, GraphCall call, Uri address, IReadOnlyList<string> preferences, CancellationToken cancellationToken)
    {
        if (token is null || AcceptsToken?.Invoke(token) == false)
        {
            return Error(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken");
        }

        var modifiers = new List<GraphFault>();
        while (NextFault(call) is { } fault)
        {
            if (fault.Kind is GraphFaultKind.Replay or GraphFaultKind.Duplicate)
            {
                modifiers.Add(fault);
                continue;
            }

            if (fault.Kind == GraphFaultKind.Timeout)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Faulted(fault);
        }

        lock (_lock)
        {
            var query = QueryHelpers.ParseQuery(address.Query);
            return call switch
            {
                GraphCall.Delta => Delta(Mailbox(mailbox), address, query, PageSize(preferences), modifiers),
                GraphCall.Event => Mailbox(mailbox).Event(EventId(address)) is { } resource ? Json(HttpStatusCode.OK, resource) : Error(HttpStatusCode.NotFound, "ErrorItemNotFound"),
                GraphCall.Instances => Instances(Mailbox(mailbox), EventId(address), query),
                _ => Error(HttpStatusCode.BadRequest, "BadRequest"),
            };
        }
    }

    private HttpResponseMessage Delta(FakeGraphMailbox mailbox, Uri address, Dictionary<string, StringValues> query, int pageSize, List<GraphFault> modifiers)
    {
        // Only the window and the two tokens: Graph refuses $top, $filter, $orderby, $expand, $search and any other
        // option on the delta.
        if (query.Keys.Any(key => !DeltaQueryOptions.Contains(key)))
        {
            return Error(HttpStatusCode.BadRequest, "BadRequest");
        }

        ResultSet result;
        var page = 0;
        if (query.TryGetValue("$skiptoken", out var skipToken))
        {
            if (Page(skipToken.ToString(), mailbox) is not { } found)
            {
                return Error(HttpStatusCode.BadRequest, "syncStateNotFound");
            }

            (result, page) = found;
        }
        else if (query.TryGetValue("$deltatoken", out var deltaToken))
        {
            if (DeltaStateId(address, deltaToken.ToString()) is not { } stateId || !_deltaStates.TryGetValue(stateId, out var state) || state.Mailbox != mailbox.Name)
            {
                return Error(HttpStatusCode.BadRequest, "syncStateNotFound");
            }

            var items = mailbox.ChangesSince(state.Sequence, state.Window, SeriesShape, SeriesChangeListsOccurrences, SeriesDeletionRemovesMasterOnly, SeriesMasterFirst, ListsSinglesWithoutDetails);
            result = NewResult(mailbox, items, pageSize, NewDeltaState(mailbox, state.Window));
        }
        else if (Window(query) is { } window)
        {
            result = NewResult(mailbox, mailbox.Snapshot(window, SeriesShape, SeriesMasterFirst, ListsSinglesWithoutDetails), pageSize, NewDeltaState(mailbox, window));
        }
        else
        {
            return Error(HttpStatusCode.BadRequest, "ErrorInvalidParameter");
        }

        var pageItems = result.Items.Skip(page * result.PageSize).Take(result.PageSize).ToList();
        var answered = new List<Dictionary<string, object?>>(pageItems);
        foreach (var modifier in modifiers)
        {
            if (modifier.Kind == GraphFaultKind.Replay && _lastDeltaPage.TryGetValue(mailbox.Name, out var lastPage))
            {
                answered.InsertRange(0, lastPage);
            }
            else if (modifier.Kind == GraphFaultKind.Duplicate && pageItems.Count > 0)
            {
                answered.Insert(1, pageItems[0]);
            }
        }

        _lastDeltaPage[mailbox.Name] = pageItems;
        var body = new Dictionary<string, object?>
        {
            ["@odata.context"] = $"{BaseUrl}$metadata#Collection(event)",
            ["value"] = answered,
        };
        if ((page + 1) * result.PageSize < result.Items.Count)
        {
            body["@odata.nextLink"] = $"{BaseUrl}me/calendarView/delta?$skiptoken={result.Id}.{page + 1}";
        }
        else
        {
            body["@odata.deltaLink"] = $"{BaseUrl}me/calendarView/delta?$deltatoken={result.DeltaState!.Id}{DeltaTokenDecoration}";
        }

        return Json(HttpStatusCode.OK, body);
    }

    // The state a delta token names: with a decoration, only a token sent exactly as issued.
    private string? DeltaStateId(Uri address, string deltaToken)
    {
        if (DeltaTokenDecoration.Length == 0)
        {
            return deltaToken;
        }

        const string TokenName = "$deltatoken=";
        var raw = address.OriginalString;
        var start = raw.IndexOf(TokenName, StringComparison.Ordinal);
        var token = start < 0 ? "" : raw[(start + TokenName.Length)..].Split('&')[0];
        return token.EndsWith(DeltaTokenDecoration, StringComparison.Ordinal) ? token[..^DeltaTokenDecoration.Length] : null;
    }

    private HttpResponseMessage Instances(FakeGraphMailbox mailbox, string seriesId, Dictionary<string, StringValues> query)
    {
        ResultSet result;
        var page = 0;
        if (query.TryGetValue("$skiptoken", out var skipToken))
        {
            if (Page(skipToken.ToString(), mailbox) is not { } found)
            {
                return Error(HttpStatusCode.BadRequest, "ErrorInvalidParameter");
            }

            (result, page) = found;
        }
        else if (Window(query) is { } window)
        {
            if (mailbox.Instances(seriesId, window) is not { } items)
            {
                return Error(HttpStatusCode.NotFound, "ErrorItemNotFound");
            }

            var top = query.TryGetValue("$top", out var topValue) && int.TryParse(topValue, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : DefaultPageSize;
            result = NewResult(mailbox, items, top, deltaState: null);
        }
        else
        {
            return Error(HttpStatusCode.BadRequest, "ErrorInvalidParameter");
        }

        var body = new Dictionary<string, object?>
        {
            ["@odata.context"] = $"{BaseUrl}$metadata#Collection(event)",
            ["value"] = result.Items.Skip(page * result.PageSize).Take(result.PageSize).ToList(),
        };
        if ((page + 1) * result.PageSize < result.Items.Count)
        {
            body["@odata.nextLink"] = $"{BaseUrl}me/events/{Uri.EscapeDataString(seriesId)}/instances?$skiptoken={result.Id}.{page + 1}";
        }

        return Json(HttpStatusCode.OK, body);
    }

    private ResultSet NewResult(FakeGraphMailbox mailbox, List<Dictionary<string, object?>> items, int pageSize, DeltaState? deltaState)
    {
        var result = new ResultSet($"result-{++_counter:000000}", mailbox.Name, items, pageSize, deltaState);
        _results.Add(result.Id, result);
        return result;
    }

    private DeltaState NewDeltaState(FakeGraphMailbox mailbox, FakeWindow window)
    {
        var state = new DeltaState($"state-{++_counter:000000}", mailbox.Name, window, mailbox.Sequence);
        _deltaStates.Add(state.Id, state);
        return state;
    }

    private (ResultSet Result, int Page)? Page(string skipToken, FakeGraphMailbox mailbox)
    {
        var separator = skipToken.LastIndexOf('.');
        if (separator < 0
            || !_results.TryGetValue(skipToken[..separator], out var result)
            || result.Mailbox != mailbox.Name
            || !int.TryParse(skipToken.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var page))
        {
            return null;
        }

        return (result, page);
    }

    private GraphFault? NextFault(GraphCall call)
    {
        lock (_lock)
        {
            var index = _faults.FindIndex(entry => entry.On == GraphCall.Any || entry.On == call);
            if (index < 0)
            {
                return null;
            }

            var fault = _faults[index].Fault;
            _faults.RemoveAt(index);
            return fault;
        }
    }

    private static HttpResponseMessage Faulted(GraphFault fault)
    {
        var response = fault.Kind switch
        {
            GraphFaultKind.Gone => Error(HttpStatusCode.Gone, "resyncRequired"),
            GraphFaultKind.SyncStateNotFound => Error(HttpStatusCode.BadRequest, "syncStateNotFound"),
            GraphFaultKind.Unauthorized => Error(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken"),
            GraphFaultKind.Forbidden => Error(HttpStatusCode.Forbidden, "ErrorAccessDenied"),
            GraphFaultKind.NotFound => Error(HttpStatusCode.NotFound, "ErrorItemNotFound"),
            GraphFaultKind.BadRequest => Error(HttpStatusCode.BadRequest, "ErrorInvalidRequest"),
            GraphFaultKind.Throttled => Error(HttpStatusCode.TooManyRequests, "TooManyRequests"),
            GraphFaultKind.ServiceUnavailable => Error(HttpStatusCode.ServiceUnavailable, "ServiceNotAvailable"),
            GraphFaultKind.InternalServerError => Error(HttpStatusCode.InternalServerError, "InternalServerError"),
            GraphFaultKind.RequestTimeout => Error(HttpStatusCode.RequestTimeout, "RequestTimeout"),
            GraphFaultKind.Unreadable => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>synthetic-unreadable-value</html>", Encoding.UTF8, "text/html") },
            _ => throw new System.Diagnostics.UnreachableException(),
        };
        if (fault.RetryAfter is { } retryAfter)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
        }

        if (fault.Kind == GraphFaultKind.Gone)
        {
            // Graph's advice to start over: the same request with an empty delta token.
            response.Headers.Location = new Uri($"{BaseUrl}me/calendarView/delta?$deltatoken=");
        }

        return response;
    }

    // A rule of CretFlow's broken, or null: both Prefer values on every request, and no $select.
    private static string? Rejection(HttpMethod method, Uri address, IReadOnlyList<string> preferences)
    {
        if (method != HttpMethod.Get)
        {
            return "not a GET";
        }

        if (!preferences.Contains(ImmutableIds, StringComparer.Ordinal))
        {
            return "no Prefer IdType=\"ImmutableId\"";
        }

        if (!preferences.Contains(UtcTimes, StringComparer.Ordinal))
        {
            return "no Prefer outlook.timezone=\"UTC\"";
        }

        if (QueryHelpers.ParseQuery(address.Query).Keys.Any(key => key.Equals("$select", StringComparison.OrdinalIgnoreCase)))
        {
            return "$select";
        }

        return null;
    }

    // Separate Prefer headers mean the same as one with the values separated by commas (RFC 7240).
    private static List<string> Preferences(HttpRequestMessage request) =>
        request.Headers.TryGetValues("Prefer", out var values)
            ? [.. values.SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))]
            : [];

    private int PageSize(IReadOnlyList<string> preferences)
    {
        const string MaximumPageSize = "odata.maxpagesize=";
        var preference = preferences.FirstOrDefault(value => value.StartsWith(MaximumPageSize, StringComparison.Ordinal));
        return preference is not null && int.TryParse(preference.AsSpan(MaximumPageSize.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0
            ? size
            : DefaultPageSize;
    }

    private static GraphCall CallOf(Uri address)
    {
        if (address.Host != "graph.microsoft.com" || !address.AbsolutePath.StartsWith("/v1.0/me/", StringComparison.Ordinal))
        {
            return GraphCall.Other;
        }

        var path = address.AbsolutePath["/v1.0/me/".Length..].Split('/');
        return path switch
        {
            ["calendarView", "delta"] => GraphCall.Delta,
            ["events", _] => GraphCall.Event,
            ["events", _, "instances"] => GraphCall.Instances,
            _ => GraphCall.Other,
        };
    }

    private static string EventId(Uri address) => Uri.UnescapeDataString(address.AbsolutePath.Split('/')[4]);

    private static FakeWindow? Window(Dictionary<string, StringValues> query)
    {
        if (!query.TryGetValue("startDateTime", out var start)
            || !query.TryGetValue("endDateTime", out var end)
            || !DateTime.TryParse(start, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var startUtc)
            || !DateTime.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var endUtc)
            || endUtc <= startUtc)
        {
            return null;
        }

        return new FakeWindow(startUtc, endUtc);
    }

    private void Enter(string mailbox)
    {
        lock (_lock)
        {
            var count = _inFlight.GetValueOrDefault(mailbox) + 1;
            _inFlight[mailbox] = count;
            _highestInFlight[mailbox] = Math.Max(_highestInFlight.GetValueOrDefault(mailbox), count);
            HighestInFlightOverall = Math.Max(HighestInFlightOverall, _inFlight.Values.Sum());
        }
    }

    private void Leave(string mailbox)
    {
        lock (_lock)
        {
            _inFlight[mailbox]--;
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode statusCode, object body) =>
        new(statusCode) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode statusCode, string code) =>
        Json(statusCode, new Dictionary<string, object?> { ["error"] = new Dictionary<string, object?> { ["code"] = code, ["message"] = "Synthetic error of the fake Graph." } });

    private sealed record DeltaState(string Id, string Mailbox, FakeWindow Window, long Sequence);

    private sealed record ResultSet(string Id, string Mailbox, List<Dictionary<string, object?>> Items, int PageSize, DeltaState? DeltaState);

    // The HTTP client factory disposes its handlers; each one is a new wrapper around the same fake.
    private sealed class Handler(FakeGraphCalendar calendar) : HttpMessageHandler
    {
        private readonly FakeGraphCalendar _calendar = calendar;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _calendar.AnswerAsync(request, cancellationToken);
    }
}

internal enum GraphCall
{
    Any,
    Delta,
    Event,
    Instances,
    Other,
}

internal enum GraphFaultKind
{
    Gone,
    SyncStateNotFound,
    Unauthorized,
    Forbidden,
    NotFound,
    BadRequest,
    Throttled,
    ServiceUnavailable,
    InternalServerError,
    RequestTimeout,
    Timeout,
    Unreadable,
    Replay,
    Duplicate,
}

// A scripted answer of the fake Graph in place of the real one.
internal sealed record GraphFault(GraphFaultKind Kind, TimeSpan? RetryAfter = null)
{
    // 410 with a Location header that carries an empty delta token.
    public static GraphFault Gone { get; } = new(GraphFaultKind.Gone);

    public static GraphFault SyncStateNotFound { get; } = new(GraphFaultKind.SyncStateNotFound);

    public static GraphFault Unauthorized { get; } = new(GraphFaultKind.Unauthorized);

    public static GraphFault Forbidden { get; } = new(GraphFaultKind.Forbidden);

    public static GraphFault NotFound { get; } = new(GraphFaultKind.NotFound);

    public static GraphFault BadRequest { get; } = new(GraphFaultKind.BadRequest);

    public static GraphFault InternalServerError { get; } = new(GraphFaultKind.InternalServerError);

    // 408, which the resilience handler repeats like a 5xx.
    public static GraphFault RequestTimeout { get; } = new(GraphFaultKind.RequestTimeout);

    // No answer until the request is cancelled, as when the client's timeout ends it.
    public static GraphFault Timeout { get; } = new(GraphFaultKind.Timeout);

    // 200 with a body that is not JSON.
    public static GraphFault Unreadable { get; } = new(GraphFaultKind.Unreadable);

    // The next delta page also lists every item of the page answered before it.
    public static GraphFault Replay { get; } = new(GraphFaultKind.Replay);

    // The next delta page lists its first item twice.
    public static GraphFault Duplicate { get; } = new(GraphFaultKind.Duplicate);

    // 429, with Retry-After when given.
    public static GraphFault Throttled(TimeSpan? retryAfter) => new(GraphFaultKind.Throttled, retryAfter);

    // 503, with Retry-After when given.
    public static GraphFault ServiceUnavailable(TimeSpan? retryAfter = null) => new(GraphFaultKind.ServiceUnavailable, retryAfter);
}

// One request as the fake received it: when (on the fake's Clock), for which mailbox, what kind, the Prefer values, the
// status it answered (0 for no answer), for a request that broke a rule, which one, and the request-id header it
// answered with, as Graph sends one with every answer.
internal sealed record FakeGraphRequest(
    DateTimeOffset At,
    string Mailbox,
    GraphCall Call,
    HttpMethod Method,
    Uri Address,
    IReadOnlyList<string> Prefer,
    int Status,
    string? Rejection,
    string RequestId);
