using System.Net;
using System.Text;
using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.Extensions.Logging.Abstractions;

namespace CretFlow.Connectors.Tests;

// The Graph calendar client against answers written by hand: the requests it sends, which answer each HTTP answer
// becomes, and that reading an answer, however malformed, never throws and never carries what Graph sent.
public sealed class GraphCalendarClientTests
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string Marker = "synthetic-unreadable-value";

    private static readonly Guid ConnectionId = new("00000000-0000-0000-0000-000000000001");
    private static readonly DateTime WindowStart = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WindowEnd = new(2027, 4, 9, 0, 0, 0, DateTimeKind.Utc);

    private readonly List<RecordedRequest> _requests = [];

    [Fact]
    public async Task StartRound_Window_SendsTheDeltaRequestWithBothPreferValuesThePageSizeAndNoSelect()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, """{"value":[],"@odata.deltaLink":"https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1"}"""));

        // Act
        var answer = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);

        // Assert
        var page = Assert.IsType<GraphDeltaAnswer.Page>(answer);
        Assert.Equal("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1", page.DeltaLink?.Value);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://graph.microsoft.com/v1.0/me/calendarView/delta?startDateTime=2026-12-03T00%3A00%3A00Z&endDateTime=2027-04-09T00%3A00%3A00Z", request.Uri);
        Assert.Equal(["IdType=\"ImmutableId\"", "outlook.timezone=\"UTC\"", "odata.maxpagesize=100"], request.Prefer);
        Assert.Equal($"Bearer {AccessToken}", request.Authorization);
        Assert.DoesNotContain("select", request.Uri, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AccessToken, request.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetEventAndListInstances_Id_EscapeItAndSendBothPreferValuesWithoutSelect()
    {
        // Arrange
        const string Id = "AAMkAD/synthetic+id=";
        var client = Client(
            Json(HttpStatusCode.OK, Event("""{"id":"AAMkAD/synthetic+id=","type":"seriesMaster","subject":"Contoso review"}""")),
            Json(HttpStatusCode.OK, """{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/events/x/instances?$skiptoken=page-2"}"""),
            Json(HttpStatusCode.OK, """{"value":[]}"""));

        // Act
        var found = await client.GetEventAsync(AccessToken, ConnectionId, Id, TestContext.Current.CancellationToken);
        var first = await client.ListInstancesAsync(AccessToken, ConnectionId, Id, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);
        var second = await client.ListInstancesAsync(AccessToken, ConnectionId, Id, WindowStart, WindowEnd, Assert.IsType<GraphInstancesAnswer.Page>(first).NextLink, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(GraphEventType.SeriesMaster, Assert.IsType<GraphEventAnswer.Found>(found).Event.Type);
        Assert.Null(Assert.IsType<GraphInstancesAnswer.Page>(second).NextLink);
        Assert.Equal(
            [
                "https://graph.microsoft.com/v1.0/me/events/AAMkAD%2Fsynthetic%2Bid%3D",
                "https://graph.microsoft.com/v1.0/me/events/AAMkAD%2Fsynthetic%2Bid%3D/instances?startDateTime=2026-12-03T00%3A00%3A00Z&endDateTime=2027-04-09T00%3A00%3A00Z&$top=100",
                "https://graph.microsoft.com/v1.0/me/events/x/instances?$skiptoken=page-2",
            ],
            _requests.Select(request => request.Uri));
        Assert.All(_requests, request =>
        {
            Assert.Equal(["IdType=\"ImmutableId\"", "outlook.timezone=\"UTC\""], request.Prefer);
            Assert.DoesNotContain("select", request.Uri, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task StartRound_StubSeriesMasterSingleEventAndRemoval_ReadsEachAsGraphSentIt()
    {
        // Arrange
        var master = Event("""{"id":"series-0001","type":"seriesMaster","subject":"Fabrikam weekly","showAs":"tentative"}""");
        var single = Event("""{"id":"event-0001","type":"singleInstance","changeKey":"ck-000001","isAllDay":false,"subject":"Contoso review","showAs":"busy","sensitivity":"private","responseStatus":{"response":"notResponded"},"isOrganizer":false,"responseRequested":true,"isCancelled":false,"location":{"displayName":"Northwind Traders"},"onlineMeeting":{"joinUrl":"https://teams.example.com/meet/1"},"organizer":{"emailAddress":{"name":"Robin Sample","address":"robin@example.com"}},"attendees":[{},{},{}],"hideAttendees":true,"body":{"contentType":"html","content":"<p>Agenda</p>"}}""");
        const string OccurrenceStub = """{"id":"series-0001-occurrence-0002","type":"occurrence","seriesMasterId":"series-0001","start":{"dateTime":"2026-12-14T09:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T10:00:00.0000000","timeZone":"UTC"}}""";
        const string Removal = """{"@odata.type":"#microsoft.graph.event","id":"event-0002","@removed":{"reason":"deleted"}}""";
        var client = Client(Json(HttpStatusCode.OK, $"{{\"value\":[{OccurrenceStub},{master},{single},{Removal}],\"@odata.nextLink\":\"https://graph.microsoft.com/v1.0/me/calendarView/delta?$skiptoken=page-2\"}}"));

        // Act
        var answer = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);

        // Assert
        var page = Assert.IsType<GraphDeltaAnswer.Page>(answer);
        Assert.Equal(["event-0002"], page.RemovedIds);
        Assert.Null(page.DeltaLink);
        Assert.NotNull(page.NextLink);
        var stub = page.Events[0];
        Assert.False(stub.HasDetails);
        Assert.Equal(GraphEventType.Occurrence, stub.Type);
        Assert.Equal("series-0001", stub.SeriesMasterId);
        Assert.Equal(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc), stub.StartUtc);
        Assert.Equal(DateTimeKind.Utc, stub.StartUtc.Kind);
        Assert.Null(stub.Subject);
        Assert.Equal(GraphEventType.SeriesMaster, page.Events[1].Type);
        Assert.True(page.Events[1].HasDetails);
        Assert.Equal("Fabrikam weekly", page.Events[1].Subject);
        Assert.Equal(
            new GraphEvent
            {
                Id = "event-0001",
                Type = GraphEventType.SingleInstance,
                ChangeKey = "ck-000001",
                StartUtc = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc),
                EndUtc = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc),
                IsAllDay = false,
                Subject = "Contoso review",
                ShowAs = "busy",
                Sensitivity = "private",
                Response = "notResponded",
                IsOrganizer = false,
                ResponseRequested = true,
                IsCancelled = false,
                Location = "Northwind Traders",
                OnlineMeetingJoinUrl = "https://teams.example.com/meet/1",
                OrganizerName = "Robin Sample",
                AttendeeCount = 3,
                HideAttendees = true,
                BodyContentType = "html",
                BodyContent = "<p>Agenda</p>",
            },
            page.Events[2]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone, "", null, typeof(GraphDeltaAnswer.SyncStateRejected))]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":"syncStateNotFound","message":"synthetic-unreadable-value"}}""", null, typeof(GraphDeltaAnswer.SyncStateRejected))]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":"ErrorItemNotFound"}}""", null, typeof(GraphDeltaAnswer.SyncStateRejected))]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"code":"InvalidAuthenticationToken"}}""", null, typeof(GraphDeltaAnswer.Unauthorized))]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":"ErrorAccessDenied"}}""", null, typeof(GraphDeltaAnswer.Forbidden))]
    [InlineData(HttpStatusCode.TooManyRequests, "", 30, typeof(GraphDeltaAnswer.Throttled))]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", 5, typeof(GraphDeltaAnswer.Throttled))]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", null, typeof(GraphDeltaAnswer.Unavailable))]
    [InlineData(HttpStatusCode.InternalServerError, "", null, typeof(GraphDeltaAnswer.Unavailable))]
    [InlineData(HttpStatusCode.Redirect, "", null, typeof(GraphDeltaAnswer.Unavailable))]
    public async Task Follow_HttpAnswer_BecomesItsAnswerClass(HttpStatusCode statusCode, string body, int? retryAfterSeconds, Type expected)
    {
        // Arrange
        var response = Json(statusCode, body);
        if (retryAfterSeconds is { } seconds)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }

        var client = Client(response);

        // Act
        var answer = await client.FollowAsync(AccessToken, ConnectionId, Link("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1"), TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType(expected, answer);
        Assert.Single(_requests);
        Assert.DoesNotContain(Marker, answer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Follow_SyncStateAnswers_CarryTheirStatusAndPlainCode()
    {
        // Arrange
        var client = Client(
            Json(HttpStatusCode.Gone, ""),
            Json(HttpStatusCode.BadRequest, """{"error":{"code":"syncStateNotFound"}}"""),
            Json(HttpStatusCode.Forbidden, """{"error":{"code":"synthetic-unreadable-value with spaces"}}"""));
        var link = Link("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1");

        // Act
        var gone = await client.FollowAsync(AccessToken, ConnectionId, link, TestContext.Current.CancellationToken);
        var notFound = await client.FollowAsync(AccessToken, ConnectionId, link, TestContext.Current.CancellationToken);
        var forbidden = await client.FollowAsync(AccessToken, ConnectionId, link, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(410, null), gone);
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(400, "syncStateNotFound"), notFound);
        Assert.Equal(new GraphDeltaAnswer.Forbidden(null), forbidden);
    }

    // The first request of a round has no sync state to reject: a refusal there is Refused, so that a caller does not
    // answer it by starting the same round again.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":"ErrorInvalidParameter"}}""", "ErrorInvalidParameter")]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":"ErrorItemNotFound"}}""", "ErrorItemNotFound")]
    [InlineData(HttpStatusCode.Gone, "", null)]
    public async Task StartRound_4xx_IsRefusedNotSyncStateRejected(HttpStatusCode statusCode, string body, string? code)
    {
        // Arrange
        var client = Client(Json(statusCode, body));

        // Act
        var answer = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.Refused((int)statusCode, code), answer);
    }

    // A 408 is a timeout that lasted through the handler's retries, never a rejected state or a refusal.
    [Fact]
    public async Task EveryCall_408_IsUnavailable()
    {
        // Arrange
        var client = new GraphCalendarClient(new HttpClient(new Stub(_requests, _ => Json(HttpStatusCode.RequestTimeout, ""))) { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);
        var link = Link("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1");

        // Act
        var round = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var follow = await client.FollowAsync(AccessToken, ConnectionId, link, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.Unavailable("HTTP 408"), round);
        Assert.Equal(new GraphDeltaAnswer.Unavailable("HTTP 408"), follow);
        Assert.Equal(new GraphEventAnswer.Unavailable("HTTP 408"), read);
        Assert.Equal(new GraphInstancesAnswer.Unavailable("HTTP 408"), instances);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData(30, 30)]
    [InlineData(120, 120)]
    [InlineData(0, 0)]
    public async Task EveryCall_429_IsThrottledForItsRetryAfterOrThirtySeconds(int? retryAfterSeconds, int expectedSeconds)
    {
        // Arrange
        var client = new GraphCalendarClient(new HttpClient(new Stub(_requests, _ =>
        {
            var response = Json(HttpStatusCode.TooManyRequests, """{"error":{"code":"TooManyRequests"}}""");
            if (retryAfterSeconds is { } seconds)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            }

            return response;
        }))
        { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);
        var expected = TimeSpan.FromSeconds(expectedSeconds);

        // Act
        var delta = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.Throttled(expected), delta);
        Assert.Equal(new GraphEventAnswer.Throttled(expected), read);
        Assert.Equal(new GraphInstancesAnswer.Throttled(expected), instances);
    }

    [Fact]
    public async Task ThrottlingAnswer_RetryAfterAsADate_IsTheTimeFromTheAnswersDate()
    {
        // Arrange
        var sent = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var response = Json(HttpStatusCode.ServiceUnavailable, "");
        response.Headers.Date = sent;
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(sent.AddSeconds(45));
        var client = Client(response);

        // Act
        var answer = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphEventAnswer.Throttled(TimeSpan.FromSeconds(45)), answer);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, typeof(GraphEventAnswer.NotFound), typeof(GraphInstancesAnswer.NotFound))]
    [InlineData(HttpStatusCode.BadRequest, typeof(GraphEventAnswer.Refused), typeof(GraphInstancesAnswer.Refused))]
    [InlineData(HttpStatusCode.Gone, typeof(GraphEventAnswer.Refused), typeof(GraphInstancesAnswer.Refused))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(GraphEventAnswer.Unauthorized), typeof(GraphInstancesAnswer.Unauthorized))]
    [InlineData(HttpStatusCode.Forbidden, typeof(GraphEventAnswer.Forbidden), typeof(GraphInstancesAnswer.Forbidden))]
    [InlineData(HttpStatusCode.BadGateway, typeof(GraphEventAnswer.Unavailable), typeof(GraphInstancesAnswer.Unavailable))]
    public async Task GetEventAndListInstances_HttpAnswer_BecomesItsAnswerClass(HttpStatusCode statusCode, Type expectedEvent, Type expectedInstances)
    {
        // Arrange
        var client = new GraphCalendarClient(new HttpClient(new Stub(_requests, _ => Json(statusCode, """{"error":{"code":"ErrorInvalidRequest"}}"""))) { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);

        // Act
        var read = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType(expectedEvent, read);
        Assert.IsType(expectedInstances, instances);
    }

    [Fact]
    public async Task GetEvent_CancelledMeeting_IsFoundWithIsCancelled()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, Event("""{"id":"event-0001","type":"singleInstance","subject":"Canceled: Contoso review","isCancelled":true}""")));

        // Act
        var answer = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);

        // Assert
        Assert.True(Assert.IsType<GraphEventAnswer.Found>(answer).Event.IsCancelled);
    }

    [Theory]
    [InlineData("http://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1", false)]
    [InlineData("https://graph.microsoft.com.example/v1.0/me/calendarView/delta?$deltatoken=state-1", false)]
    [InlineData("https://graph.contoso.example/v1.0/me/calendarView/delta?$deltatoken=state-1", false)]
    [InlineData("https://graph.microsoft.com:8443/v1.0/me/calendarView/delta?$deltatoken=state-1", false)]
    [InlineData("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=state-1", true)]
    public async Task FollowAndListInstances_LinkOnAnotherHostOrOverHttp_IsRefusedWithoutARequest(string address, bool withUserInfo)
    {
        // Arrange
        var client = Client();
        var link = Link(withUserInfo ? new UriBuilder(address) { UserName = "alex" }.Uri.AbsoluteUri : address);

        // Act
        var delta = await client.FollowAsync(AccessToken, ConnectionId, link, TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, link, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(0, "linkRefused"), delta);
        Assert.Equal(new GraphInstancesAnswer.Refused(0, "linkRefused"), instances);
        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("synthetic-unreadable-value")]
    [InlineData("""["synthetic-unreadable-value"]""")]
    [InlineData("""{"value":"synthetic-unreadable-value","@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[]}""")]
    [InlineData("""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/n","@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[],"@odata.nextLink":"synthetic-unreadable-value"}""")]
    [InlineData("""{"value":[],"@odata.nextLink":"/v1.0/me/calendarView/delta?$skiptoken=synthetic-unreadable-value"}""")]
    [InlineData("""{"value":[],"@odata.deltaLink":"file:///v1.0/me/calendarView/delta?$deltatoken=synthetic-unreadable-value"}""")]
    [InlineData("""{"value":[],"@odata.deltaLink":42}""")]
    [InlineData("""{"value":[42],"@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[{"subject":"synthetic-unreadable-value","start":{"dateTime":"2026-12-14T09:00:00","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T10:00:00","timeZone":"UTC"}}],"@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[{"id":"event-0001","subject":"synthetic-unreadable-value","start":{"dateTime":"2026-12-14T09:00:00","timeZone":"Pacific Standard Time"},"end":{"dateTime":"2026-12-14T10:00:00","timeZone":"Pacific Standard Time"}}],"@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[{"id":"event-0001","subject":"synthetic-unreadable-value","start":{"dateTime":"synthetic-unreadable-value","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T10:00:00","timeZone":"UTC"}}],"@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[{"id":"event-0001","subject":"synthetic-unreadable-value","start":"2026-12-14T09:00:00Z","end":{"dateTime":"2026-12-14T10:00:00","timeZone":"UTC"}}],"@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[{"id":42,"@removed":{"reason":"deleted"}}],"@odata.deltaLink":"https://graph.microsoft.com/d"}""")]
    [InlineData("""{"value":[{"id":"event-0001","subject":"synthetic-unreadable-value", "start": }""")]
    public async Task EveryCall_UnreadableSuccessAnswer_IsUnavailableNeverThrowsAndCarriesNothingGraphSent(string body)
    {
        // Arrange
        var client = new GraphCalendarClient(new HttpClient(new Stub(_requests, _ => Json(HttpStatusCode.OK, body))) { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);

        // Act
        var delta = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.Unavailable>(delta);
        Assert.True(read is GraphEventAnswer.Unavailable, $"The read was {read}.");
        Assert.True(instances is GraphInstancesAnswer.Unavailable or GraphInstancesAnswer.Page { Events.Count: 0 }, $"The instances read was {instances}.");
        Assert.All(new object[] { delta, read, instances }, answer => Assert.DoesNotContain(Marker, answer.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetEvent_DetailsOfAnUnexpectedShape_AreReadAsAbsentWithoutThrowing()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, Event("""{"id":"event-0001","type":"somethingNew","subject":42,"showAs":null,"responseStatus":"accepted","location":["synthetic-unreadable-value"],"onlineMeeting":"synthetic-unreadable-value","organizer":{"emailAddress":"synthetic-unreadable-value"},"attendees":{},"isCancelled":"yes","body":"synthetic-unreadable-value"}""")));

        // Act
        var answer = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);

        // Assert
        var graphEvent = Assert.IsType<GraphEventAnswer.Found>(answer).Event;
        Assert.Equal(GraphEventType.Unknown, graphEvent.Type);
        Assert.False(graphEvent.HasDetails);
        Assert.Null(graphEvent.Response);
        Assert.Null(graphEvent.Location);
        Assert.Null(graphEvent.OnlineMeetingJoinUrl);
        Assert.Null(graphEvent.OrganizerName);
        Assert.Null(graphEvent.AttendeeCount);
        Assert.Null(graphEvent.IsCancelled);
        Assert.Null(graphEvent.BodyContent);
    }

    [Fact]
    public async Task EveryCall_ConnectionFailureOrTimeout_IsUnavailableWithoutTheExceptionsMessage()
    {
        // Arrange
        var failures = new Queue<Exception>([new HttpRequestException(Marker), new TaskCanceledException(Marker), new InvalidOperationException(Marker)]);
        var client = new GraphCalendarClient(new HttpClient(new Stub(_requests, _ => throw failures.Dequeue())) { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);

        // Act
        var delta = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.DoesNotContain(Marker, Assert.IsType<GraphDeltaAnswer.Unavailable>(delta).Cause, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, Assert.IsType<GraphEventAnswer.Unavailable>(read).Cause, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, Assert.IsType<GraphInstancesAnswer.Unavailable>(instances).Cause, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryCall_CallerCancels_IsCancelledNotAnAnswer()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var client = new GraphCalendarClient(new HttpClient(new Stub(_requests, _ =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException();
        }))
        { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);

        // Act
        var cancelled = await Record.ExceptionAsync(() => client.GetEventAsync(AccessToken, ConnectionId, "event-0001", cancellation.Token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(cancelled);
    }

    // The string a caller stores is the link as Graph sent it: escaped characters (%7E included, which a plain Uri
    // would unescape) and a literal + survive the answer, the store and FollowAsync byte for byte, and the carrier's
    // ToString shows none of it.
    [Fact]
    public async Task DeltaLink_TokenWithEscapes_SurvivesTheStoreAndFollowAsyncByteForByte()
    {
        // Arrange
        const string Sent = "https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=synthetic%2Btoken%2Fpart%3D%3D+more%7Eend";
        var body = $$"""{"value":[],"@odata.deltaLink":"{{Sent}}"}""";
        var client = Client(Json(HttpStatusCode.OK, body), Json(HttpStatusCode.OK, body));

        // Act
        var link = Assert.IsType<GraphDeltaAnswer.Page>(await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken)).DeltaLink!;
        var stored = link.Value;
        var restored = GraphLink.TryCreate(stored, out var read) ? read : null;
        var followed = await client.FollowAsync(AccessToken, ConnectionId, restored!, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(Sent, stored);
        Assert.Equal(link, restored);
        Assert.IsType<GraphDeltaAnswer.Page>(followed);
        Assert.Equal(Sent, _requests[1].Uri);
        Assert.Equal(Sent[Sent.IndexOf("/v1.0", StringComparison.Ordinal)..], _requests[1].PathAndQuery);
        Assert.DoesNotContain("deltatoken", link.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("deltatoken", followed.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_EventAndPages_ShowNoCalendarContentAndNoLink()
    {
        // Arrange
        var graphEvent = new GraphEvent
        {
            Id = "event-0001",
            Type = GraphEventType.SingleInstance,
            StartUtc = WindowStart,
            EndUtc = WindowEnd,
            Subject = $"{Marker}-subject",
            Location = $"{Marker}-location",
            OrganizerName = $"{Marker}-organizer",
            BodyContent = $"{Marker}-body",
            OnlineMeetingJoinUrl = $"https://teams.example.com/{Marker}",
        };
        var link = Link($"https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken={Marker}");

        // Act
        string[] texts =
        [
            graphEvent.ToString(),
            new GraphDeltaAnswer.Page([graphEvent], ["event-0002"], NextLink: null, link).ToString(),
            new GraphEventAnswer.Found(graphEvent).ToString(),
            new GraphInstancesAnswer.Page([graphEvent], link).ToString(),
        ];

        // Assert
        Assert.All(texts, text => Assert.DoesNotContain(Marker, text, StringComparison.Ordinal));
    }

    private static GraphLink Link(string value) => GraphLink.TryCreate(value, out var link) ? link : throw new ArgumentException("Not a link.", nameof(value));

    private GraphCalendarClient Client(params HttpResponseMessage[] responses)
    {
        var queue = new Queue<HttpResponseMessage>(responses);
        return new GraphCalendarClient(new HttpClient(new Stub(_requests, _ => queue.Dequeue())) { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);
    }

    // An event with the times every read carries, and the members given.
    private static string Event(string members) =>
        members[..^1] + ""","start":{"dateTime":"2026-12-14T09:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-14T10:00:00.0000000","timeZone":"UTC"}}""";

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string body) =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record RecordedRequest(HttpMethod Method, string Uri, string PathAndQuery, string? Authorization, IReadOnlyList<string> Prefer);

    private sealed class Stub(List<RecordedRequest> requests, Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly List<RecordedRequest> _recorded = requests;
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var prefer = request.Headers.TryGetValues("Prefer", out var values) ? values.ToList() : [];
            _recorded.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsoluteUri, request.RequestUri.PathAndQuery, request.Headers.Authorization?.ToString(), prefer));
            return Task.FromResult(_answer(request));
        }
    }
}
