using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace CretFlow.Connectors.Microsoft365.Graph;

// The default calendar of a Microsoft 365 mailbox through Graph v1.0. Every request carries the immutable-id and UTC
// preferences and no $select, holds the mailbox gate of its connection, and sends the access token in the
// Authorization header only. Reading an answer never throws, and no answer carries what Graph sent beyond the typed
// event; a failure's cause names a status or an exception type only.
public interface IGraphCalendarClient
{
    // GET /v1.0/me/calendarView/delta for the window: the first page of a new round.
    Task<GraphDeltaAnswer> StartRoundAsync(string accessToken, Guid connectionId, DateTime windowStartUtc, DateTime windowEndUtc, CancellationToken cancellationToken);

    // A next or delta link as Graph gave it. Any link that is not HTTPS on graph.microsoft.com is SyncStateRejected
    // without a request.
    Task<GraphDeltaAnswer> FollowAsync(string accessToken, Guid connectionId, GraphLink nextOrDeltaLink, CancellationToken cancellationToken);

    // GET /v1.0/me/events/{id}.
    Task<GraphEventAnswer> GetEventAsync(string accessToken, Guid connectionId, string eventId, CancellationToken cancellationToken);

    // GET /v1.0/me/events/{id}/instances for the window, 100 to a page; with a next link, that page under the rule of
    // FollowAsync.
    Task<GraphInstancesAnswer> ListInstancesAsync(
        string accessToken,
        Guid connectionId,
        string seriesMasterId,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        GraphLink? nextLink,
        CancellationToken cancellationToken);
}

// Every answer that is not a success leaves one Warning (REQ-055): the operation, the answer, the path without its
// query, the status and Graph's request id, and for throttling the wait. Never the query, a link, a token or what an
// event holds; the ids in a path are ids (REQ-060).
public sealed partial class GraphCalendarClient(HttpClient httpClient, GraphMailboxGate mailboxGate, ILogger<GraphCalendarClient> logger) : IGraphCalendarClient
{
    private const string LinkRefused = "linkRefused";
    private const int MaximumCodeLength = 100;
    private const string UnreadableAnswer = "an unreadable answer";

    private static readonly string[] Preferences = ["IdType=\"ImmutableId\"", "outlook.timezone=\"UTC\""];
    private static readonly string PageSizePreference = $"odata.maxpagesize={GraphCalendarApi.PageSize}";

    private readonly HttpClient _httpClient = httpClient;
    private readonly GraphMailboxGate _mailboxGate = mailboxGate;
    private readonly ILogger<GraphCalendarClient> _logger = logger;

    public async Task<GraphDeltaAnswer> StartRoundAsync(string accessToken, Guid connectionId, DateTime windowStartUtc, DateTime windowEndUtc, CancellationToken cancellationToken)
    {
        var address = new Uri($"v1.0/me/calendarView/delta?{Window(windowStartUtc, windowEndUtc)}", UriKind.Relative);
        var reply = await SendAsync(accessToken, connectionId, address, isDelta: true, cancellationToken);
        return Logged("StartRound", reply, DeltaAnswer(reply, isFirstRequest: true));
    }

    public async Task<GraphDeltaAnswer> FollowAsync(string accessToken, Guid connectionId, GraphLink nextOrDeltaLink, CancellationToken cancellationToken)
    {
        if (!GraphCalendarApi.IsGraphLink(nextOrDeltaLink))
        {
            return Logged("Follow", NotSent, new GraphDeltaAnswer.SyncStateRejected(0, LinkRefused));
        }

        var reply = await SendAsync(accessToken, connectionId, nextOrDeltaLink.Address, isDelta: true, cancellationToken);
        return Logged("Follow", reply, DeltaAnswer(reply, isFirstRequest: false));
    }

    public async Task<GraphEventAnswer> GetEventAsync(string accessToken, Guid connectionId, string eventId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(eventId);
        var address = new Uri($"v1.0/me/events/{Uri.EscapeDataString(eventId)}", UriKind.Relative);
        var reply = await SendAsync(accessToken, connectionId, address, isDelta: false, cancellationToken);
        return Logged<GraphEventAnswer>("GetEvent", reply, reply.Outcome switch
        {
            Outcome.Ok => GraphEventReader.Event(reply.Body) is { } graphEvent ? new GraphEventAnswer.Found(graphEvent) : new GraphEventAnswer.Unavailable(UnreadableAnswer),
            Outcome.NotFound => new GraphEventAnswer.NotFound(),
            Outcome.Refused => new GraphEventAnswer.Refused(reply.Status, reply.ErrorCode),
            Outcome.Unauthorized => new GraphEventAnswer.Unauthorized(),
            Outcome.Forbidden => new GraphEventAnswer.Forbidden(reply.ErrorCode),
            Outcome.Throttled => new GraphEventAnswer.Throttled(reply.RetryAfter),
            Outcome.Unavailable => new GraphEventAnswer.Unavailable(reply.Cause!),
            _ => throw new System.Diagnostics.UnreachableException(),
        });
    }

    public async Task<GraphInstancesAnswer> ListInstancesAsync(
        string accessToken,
        Guid connectionId,
        string seriesMasterId,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        GraphLink? nextLink,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(seriesMasterId);
        if (nextLink is not null && !GraphCalendarApi.IsGraphLink(nextLink))
        {
            return Logged("ListInstances", NotSent, new GraphInstancesAnswer.Refused(0, LinkRefused));
        }

        var address = nextLink?.Address ?? new Uri(
            $"v1.0/me/events/{Uri.EscapeDataString(seriesMasterId)}/instances?{Window(windowStartUtc, windowEndUtc)}&$top={GraphCalendarApi.PageSize}",
            UriKind.Relative);
        var reply = await SendAsync(accessToken, connectionId, address, isDelta: false, cancellationToken);
        return Logged<GraphInstancesAnswer>("ListInstances", reply, reply.Outcome switch
        {
            Outcome.Ok => GraphEventReader.InstancesPage(reply.Body) is { } page ? new GraphInstancesAnswer.Page(page.Events, page.NextLink) : new GraphInstancesAnswer.Unavailable(UnreadableAnswer),
            Outcome.NotFound => new GraphInstancesAnswer.NotFound(),
            Outcome.Refused => new GraphInstancesAnswer.Refused(reply.Status, reply.ErrorCode),
            Outcome.Unauthorized => new GraphInstancesAnswer.Unauthorized(),
            Outcome.Forbidden => new GraphInstancesAnswer.Forbidden(reply.ErrorCode),
            Outcome.Throttled => new GraphInstancesAnswer.Throttled(reply.RetryAfter),
            Outcome.Unavailable => new GraphInstancesAnswer.Unavailable(reply.Cause!),
            _ => throw new System.Diagnostics.UnreachableException(),
        });
    }

    // A 404 on a delta link means its state is gone, like any other 4xx there but 401, 403, 408 and 429. On the first
    // request of a round no state exists yet: the same answers are a refusal.
    private static GraphDeltaAnswer DeltaAnswer(Reply reply, bool isFirstRequest) => reply.Outcome switch
    {
        Outcome.Ok => GraphEventReader.DeltaPage(reply.Body) is { } page ? new GraphDeltaAnswer.Page(page.Events, page.RemovedIds, page.NextLink, page.DeltaLink) : new GraphDeltaAnswer.Unavailable(UnreadableAnswer),
        Outcome.NotFound or Outcome.Refused when isFirstRequest => new GraphDeltaAnswer.Refused(reply.Status, reply.ErrorCode),
        Outcome.NotFound or Outcome.Refused => new GraphDeltaAnswer.SyncStateRejected(reply.Status, reply.ErrorCode),
        Outcome.Unauthorized => new GraphDeltaAnswer.Unauthorized(),
        Outcome.Forbidden => new GraphDeltaAnswer.Forbidden(reply.ErrorCode),
        Outcome.Throttled => new GraphDeltaAnswer.Throttled(reply.RetryAfter),
        Outcome.Unavailable => new GraphDeltaAnswer.Unavailable(reply.Cause!),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    private static string Window(DateTime windowStartUtc, DateTime windowEndUtc) =>
        $"startDateTime={Uri.EscapeDataString(Utc(windowStartUtc))}&endDateTime={Uri.EscapeDataString(Utc(windowEndUtc))}";

    private static string Utc(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
        return utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private async Task<Reply> SendAsync(string accessToken, Guid connectionId, Uri address, bool isDelta, CancellationToken cancellationToken)
    {
        using var passage = await _mailboxGate.EnterAsync(connectionId, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        foreach (var preference in Preferences)
        {
            request.Headers.TryAddWithoutValidation("Prefer", preference);
        }

        if (isDelta)
        {
            request.Headers.TryAddWithoutValidation("Prefer", PageSizePreference);
        }

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return Classify(response, body) with { Path = PathOf(request), RequestId = RequestIdOf(response) };
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Only the type: an exception's message is not guaranteed to leave the request out.
            return Reply.Failed(Outcome.Unavailable, 0, cause: $"no answer ({exception.GetType().Name})") with { Path = PathOf(request) };
        }
    }

    // The path only, without the query, which holds the delta or skip token; a path holds ids at most.
    private static string? PathOf(HttpRequestMessage request) => request.RequestUri switch
    {
        { IsAbsoluteUri: true } address => address.AbsolutePath,
        { } address => address.OriginalString.Split('?')[0],
        null => null,
    };

    // Graph's request-id, which Microsoft's support asks for; kept only when it is the GUID Graph sends.
    private static string? RequestIdOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("request-id", out var values) && Guid.TryParse(values.FirstOrDefault(), out var requestId)
            ? requestId.ToString("D")
            : null;

    private TAnswer Logged<TAnswer>(string operation, Reply reply, TAnswer answer)
        where TAnswer : class
    {
        if (answer is GraphDeltaAnswer.Page or GraphEventAnswer.Found or GraphInstancesAnswer.Page)
        {
            return answer;
        }

        var name = answer.GetType().Name;
        var detail = reply.ErrorCode ?? reply.Cause ?? (reply.Outcome == Outcome.Ok ? UnreadableAnswer : "none");
        var path = reply.Path ?? "none";
        var requestId = reply.RequestId ?? "none";
        TimeSpan? retryAfter = answer switch
        {
            GraphDeltaAnswer.Throttled throttled => throttled.RetryAfter,
            GraphEventAnswer.Throttled throttled => throttled.RetryAfter,
            GraphInstancesAnswer.Throttled throttled => throttled.RetryAfter,
            _ => null,
        };
        if (retryAfter is { } wait)
        {
            LogThrottled(_logger, operation, name, reply.Status, path, requestId, wait.TotalSeconds);
        }
        else
        {
            LogFailed(_logger, operation, name, detail, reply.Status, path, requestId);
        }

        return answer;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Graph {Operation} answered {Answer} ({Detail}): status {Status}, path {Path}, request id {RequestId}")]
    private static partial void LogFailed(ILogger logger, string operation, string answer, string detail, int status, string path, string requestId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Graph {Operation} answered {Answer}: status {Status}, path {Path}, request id {RequestId}, wait {RetryAfterSeconds} s")]
    private static partial void LogThrottled(ILogger logger, string operation, string answer, int status, string path, string requestId, double retryAfterSeconds);

    private static Reply Classify(HttpResponseMessage response, string body)
    {
        var status = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
        {
            return GraphEventReader.Object(body) is { } parsed ? new Reply(Outcome.Ok, parsed, status, null, default, null) : Reply.Failed(Outcome.Unavailable, status, cause: UnreadableAnswer);
        }

        if (GraphCalendarApi.IsThrottling(response))
        {
            return Reply.Failed(Outcome.Throttled, status, retryAfter: RetryAfter(response));
        }

        var code = ErrorCode(body);
        return status switch
        {
            401 => Reply.Failed(Outcome.Unauthorized, status),
            403 => Reply.Failed(Outcome.Forbidden, status, code),
            404 => Reply.Failed(Outcome.NotFound, status, code),
            408 => Reply.Failed(Outcome.Unavailable, status, cause: $"HTTP {status}"),
            >= 400 and < 500 => Reply.Failed(Outcome.Refused, status, code),
            _ => Reply.Failed(Outcome.Unavailable, status, cause: $"HTTP {status}"),
        };
    }

    private static TimeSpan RetryAfter(HttpResponseMessage response)
    {
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } when response.Headers.Date is { } sent => date - sent,
            _ => GraphCalendarApi.DefaultRetryAfter,
        };
        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    // Graph's error body: {"error": {"code": "syncStateNotFound", "message": "..."}}. Only a plain code is kept.
    private static string? ErrorCode(string body)
    {
        if (GraphEventReader.Object(body) is not { } root
            || !root.TryGetProperty("error", out var error)
            || error.ValueKind != JsonValueKind.Object
            || !error.TryGetProperty("code", out var code)
            || code.ValueKind != JsonValueKind.String
            || code.GetString() is not { Length: > 0 and <= MaximumCodeLength } text)
        {
            return null;
        }

        return text.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.') ? text : null;
    }

    private enum Outcome
    {
        Ok,
        NotFound,
        Refused,
        Unauthorized,
        Forbidden,
        Throttled,
        Unavailable,
    }

    private static readonly Reply NotSent = Reply.Failed(Outcome.Refused, 0, LinkRefused);

    private readonly record struct Reply(Outcome Outcome, JsonElement Body, int Status, string? ErrorCode, TimeSpan RetryAfter, string? Cause)
    {
        // The path of the request without its query, and Graph's request id; null when no request or no answer.
        public string? Path { get; init; }

        public string? RequestId { get; init; }

        public static Reply Failed(Outcome outcome, int status, string? code = null, TimeSpan retryAfter = default, string? cause = null) =>
            new(outcome, default, status, code, retryAfter, cause);
    }
}
