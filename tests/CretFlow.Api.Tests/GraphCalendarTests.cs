using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// The Graph calendar client as the application registers it, against the fake Graph: the Prefer values and no
// $select on every request (REQ-019), the answer classes through the real resilience handler, which repeats a 5xx but
// never throttling (REQ-045), one request in flight per mailbox for every caller (REQ-046), and logs without what
// Graph sent.
public sealed class GraphCalendarTests : IDisposable
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string OtherAccessToken = "synthetic-access-token-2";

    private static readonly Guid ConnectionId = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherConnectionId = new("00000000-0000-0000-0000-000000000002");
    private static readonly DateTime WindowStart = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WindowEnd = new(2027, 4, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Monday = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private readonly TestDirectory _directory = new();
    private readonly FakeGraphCalendar _graph = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task EveryCall_AgainstTheFakeGraph_CarriesBothPreferValuesAndNoSelect()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var series = _graph.AddSeries("Fabrikam weekly", Monday, TimeSpan.FromHours(1), count: 10);
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();

        // Act
        var round = Assert.IsType<GraphDeltaAnswer.Page>(await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken));
        var changes = await client.FollowAsync(AccessToken, ConnectionId, round.DeltaLink!, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.Page>(changes);
        Assert.IsType<GraphEventAnswer.Found>(read);
        Assert.IsType<GraphInstancesAnswer.Page>(instances);
        Assert.Empty(_graph.RejectedRequests);
        Assert.Equal(4, _graph.Requests.Count);
        Assert.All(_graph.Requests, request =>
        {
            Assert.Contains("IdType=\"ImmutableId\"", request.Prefer);
            Assert.Contains("outlook.timezone=\"UTC\"", request.Prefer);
            Assert.DoesNotContain("select", Uri.UnescapeDataString(request.Address.Query), StringComparison.OrdinalIgnoreCase);
        });
        Assert.All(_graph.Requests.Where(request => request.Call == GraphCall.Delta), request => Assert.Contains("odata.maxpagesize=100", request.Prefer));
    }

    [Fact]
    public async Task Follow_GoneSyncStateNotFoundAndNotFoundOnALink_AreSyncStateRejected()
    {
        // Arrange
        _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        var deltaLink = Assert.IsType<GraphDeltaAnswer.Page>(await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken)).DeltaLink!;
        _graph.FailNext(GraphFault.Gone);
        _graph.FailNext(GraphFault.SyncStateNotFound);
        _graph.FailNext(GraphFault.NotFound);

        // Act
        var gone = await client.FollowAsync(AccessToken, ConnectionId, deltaLink, TestContext.Current.CancellationToken);
        var syncStateNotFound = await client.FollowAsync(AccessToken, ConnectionId, deltaLink, TestContext.Current.CancellationToken);
        var notFound = await client.FollowAsync(AccessToken, ConnectionId, deltaLink, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(410, "resyncRequired"), gone);
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(400, "syncStateNotFound"), syncStateNotFound);
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(404, "ErrorItemNotFound"), notFound);
        Assert.Equal(4, _graph.Requests.Count);
    }

    [Fact]
    public async Task Follow_401_IsUnauthorizedAndSentOnce()
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        _graph.FailNext(GraphFault.Unauthorized);

        // Act
        var answer = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.Unauthorized>(answer);
        Assert.Single(_graph.Requests);
    }

    [Theory]
    [InlineData(429, 30)]
    [InlineData(503, 5)]
    public async Task EveryCall_ThrottlingWithRetryAfter_IsThrottledAndNotRetriedByTheHandler(int status, int retryAfterSeconds)
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        var retryAfter = TimeSpan.FromSeconds(retryAfterSeconds);
        var fault = status == 429 ? GraphFault.Throttled(retryAfter) : GraphFault.ServiceUnavailable(retryAfter);
        _graph.FailNext(fault, GraphCall.Delta);
        _graph.FailNext(fault, GraphCall.Event);
        _graph.FailNext(fault, GraphCall.Instances);

        // Act
        var delta = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.Throttled(retryAfter), delta);
        Assert.Equal(new GraphEventAnswer.Throttled(retryAfter), read);
        Assert.Equal(new GraphInstancesAnswer.Throttled(retryAfter), instances);
        Assert.Equal([status, status, status], _graph.Requests.Select(request => request.Status));
    }

    [Fact]
    public async Task EveryCall_429WithoutRetryAfter_IsThrottledForThirtySecondsAndSentOnce()
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        _graph.FailNext(GraphFault.Throttled(retryAfter: null));

        // Act
        var answer = await client.GetEventAsync(AccessToken, ConnectionId, "event-0001", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphEventAnswer.Throttled(TimeSpan.FromSeconds(30)), answer);
        Assert.Single(_graph.Requests);
    }

    [Fact]
    public async Task EveryCall_5xxWithoutRetryAfter_IsRetriedByTheHandlerAndAnsweredWhenGraphRecovers()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var series = _graph.AddSeries("Fabrikam weekly", Monday, TimeSpan.FromHours(1), count: 10);
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        _graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Delta);
        _graph.FailNext(GraphFault.InternalServerError, GraphCall.Event);
        _graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Instances);

        // Act
        var delta = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var read = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        var instances = await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.Page>(delta);
        Assert.IsType<GraphEventAnswer.Found>(read);
        Assert.IsType<GraphInstancesAnswer.Page>(instances);
        Assert.Equal([503, 200, 500, 200, 503, 200], _graph.Requests.Select(request => request.Status));
    }

    [Fact]
    public async Task EveryCall_5xxThatLasts_IsUnavailableAfterTheHandlersRetries()
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        _graph.FailNext(GraphFault.ServiceUnavailable(), times: 20);

        // Act
        var answer = await client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphInstancesAnswer.Unavailable("HTTP 503"), answer);
        Assert.True(_graph.Requests.Count > 1, "The handler did not repeat the request.");
        Assert.All(_graph.Requests, request => Assert.Equal(503, request.Status));
    }

    [Fact]
    public async Task EveryCall_TenConcurrentCallsForOneConnection_NeverHaveTwoRequestsInFlight()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var series = _graph.AddSeries("Fabrikam weekly", Monday, TimeSpan.FromHours(1), count: 10);
        _graph.WhileInFlight = async (_, cancellationToken) => await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        using var application = Application();
        var cancellationToken = TestContext.Current.CancellationToken;

        // Act: every caller resolves its own client, as each run does; the gate is the application's.
        var calls = Enumerable.Range(0, 10).Select(i =>
        {
            var client = application.Services.GetRequiredService<IGraphCalendarClient>();
            return (i % 3) switch
            {
                0 => (Task)client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, cancellationToken),
                1 => client.GetEventAsync(AccessToken, ConnectionId, single, cancellationToken),
                _ => client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, cancellationToken),
            };
        }).ToList();
        await Task.WhenAll(calls).WaitAsync(TimeSpan.FromMinutes(1), cancellationToken);

        // Assert
        Assert.Equal(10, _graph.Requests.Count);
        Assert.Equal(1, _graph.HighestInFlight());
        Assert.Contains(_graph.Requests, request => request.Call == GraphCall.Instances);
    }

    [Fact]
    public async Task EveryCall_CallsForTwoConnections_AreInFlightTogether()
    {
        // Arrange
        _graph.MailboxOfToken = token => token == AccessToken ? FakeGraphCalendar.DefaultMailboxName : "robin@example.com";
        var bothInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        _graph.WhileInFlight = async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                bothInFlight.SetResult();
            }

            await bothInFlight.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        };
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        var cancellationToken = TestContext.Current.CancellationToken;

        // Act
        var first = client.ListInstancesAsync(AccessToken, ConnectionId, "series-0001", WindowStart, WindowEnd, nextLink: null, cancellationToken);
        var second = client.StartRoundAsync(OtherAccessToken, OtherConnectionId, WindowStart, WindowEnd, cancellationToken);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromMinutes(1), cancellationToken);

        // Assert
        Assert.Equal(2, _graph.HighestInFlightOverall);
        Assert.Equal(1, _graph.HighestInFlight());
        Assert.Equal(1, _graph.HighestInFlight("robin@example.com"));
    }

    [Fact]
    public async Task Logs_RoundReadAndInstances_ContainNoIdLinkOrCalendarContent()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1), new FakeEventDetails { Location = "Northwind Traders office", BodyContent = "Agenda for Fabrikam" });
        var series = _graph.AddSeries("Fabrikam weekly", Monday, TimeSpan.FromHours(1), count: 10);
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();

        // Act
        var round = Assert.IsType<GraphDeltaAnswer.Page>(await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken));
        _graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Delta);
        await client.FollowAsync(AccessToken, ConnectionId, round.DeltaLink!, TestContext.Current.CancellationToken);
        await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);

        // Assert
        var deltaToken = round.DeltaLink!.Value[(round.DeltaLink.Value.IndexOf('=', StringComparison.Ordinal) + 1)..];
        string[] values = [single, series, deltaToken, "Contoso review", "Fabrikam weekly", "Northwind Traders office", "Agenda for Fabrikam", AccessToken, "/me/events/", "calendarView"];
        Assert.All(application.Logs.Entries, entry => Assert.All(values, value => Assert.DoesNotContain(value, entry.Message, StringComparison.Ordinal)));
    }

    // REQ-055: a failing Graph request leaves one Warning with the operation, the path without its query, the status and
    // Graph's request id (and for throttling the wait); never the delta token, a link or what the event holds.
    [Fact]
    public async Task Logs_FailingRequests_CarryOperationPathStatusAndRequestIdButNoDeltaToken()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        using var application = Application();
        var client = application.Services.GetRequiredService<IGraphCalendarClient>();
        var round = Assert.IsType<GraphDeltaAnswer.Page>(await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken));
        _graph.FailNext(GraphFault.SyncStateNotFound, GraphCall.Delta);
        _graph.FailNext(GraphFault.Throttled(TimeSpan.FromSeconds(30)), GraphCall.Event);

        // Act
        var rejected = await client.FollowAsync(AccessToken, ConnectionId, round.DeltaLink!, TestContext.Current.CancellationToken);
        var throttled = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.SyncStateRejected>(rejected);
        Assert.IsType<GraphEventAnswer.Throttled>(throttled);
        var requests = _graph.Requests;
        var lines = application.Logs.Entries.Where(entry => entry.Category == typeof(GraphCalendarClient).FullName).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, line.Level));
        Assert.Contains("Follow", lines[0].Message, StringComparison.Ordinal);
        Assert.Contains("SyncStateRejected", lines[0].Message, StringComparison.Ordinal);
        Assert.Contains("/v1.0/me/calendarView/delta", lines[0].Message, StringComparison.Ordinal);
        Assert.Contains("400", lines[0].Message, StringComparison.Ordinal);
        Assert.Contains(requests[1].RequestId, lines[0].Message, StringComparison.Ordinal);
        Assert.Contains("GetEvent", lines[1].Message, StringComparison.Ordinal);
        Assert.Contains($"/v1.0/me/events/{single}", lines[1].Message, StringComparison.Ordinal);
        Assert.Contains("429", lines[1].Message, StringComparison.Ordinal);
        Assert.Contains("30", lines[1].Message, StringComparison.Ordinal);
        Assert.Contains(requests[2].RequestId, lines[1].Message, StringComparison.Ordinal);
        var deltaToken = round.DeltaLink!.Value[(round.DeltaLink.Value.IndexOf('=', StringComparison.Ordinal) + 1)..];
        string[] values = [deltaToken, "$deltatoken", "Contoso review", AccessToken, "?"];
        Assert.All(lines, line => Assert.All(values, value => Assert.DoesNotContain(value, line.Message, StringComparison.Ordinal)));
        Assert.All(application.Logs.Entries, entry => Assert.DoesNotContain(deltaToken, entry.Message, StringComparison.Ordinal));
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithGraphCalendar(_graph);
}
