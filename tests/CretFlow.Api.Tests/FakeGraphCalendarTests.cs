using System.Net;
using System.Text.Json;
using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The fake Graph's own behaviour, read through the real client: rounds, changes, the three series shapes and their
// switches, instances, single reads, scripted faults and its checks. The trigger's tests (S-045) rely on each.
public sealed class FakeGraphCalendarTests
{
    private const string AccessToken = "synthetic-access-token-1";

    private static readonly Guid ConnectionId = new("00000000-0000-0000-0000-000000000001");
    private static readonly DateTime WindowStart = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WindowEnd = new(2027, 4, 2, 0, 0, 0, DateTimeKind.Utc);

    // A Monday inside the window, and a weekly series that started four weeks before the window.
    private static readonly DateTime Monday = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SeriesStart = new(2026, 11, 9, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeGraphCalendar _graph = new();

    [Fact]
    public async Task Round_MailboxOf250Events_ReturnsThreePagesAndADeltaLink()
    {
        // Arrange
        for (var i = 0; i < 250; i++)
        {
            _graph.Add($"Contoso review {i:000}", Monday.AddHours(i), TimeSpan.FromMinutes(30));
        }

        // Act
        var round = await RoundAsync();

        // Assert
        Assert.Equal([100, 100, 50], round.Pages.Select(page => page.Events.Count));
        Assert.All(round.Pages.Take(2), page => Assert.True(page.NextLink is not null && page.DeltaLink is null));
        Assert.True(round.Pages[2].NextLink is null && round.Pages[2].DeltaLink is not null);
        Assert.Equal(250, round.Events.Select(graphEvent => graphEvent.Id).Distinct().Count());
        Assert.All(round.Events, graphEvent => Assert.Equal(GraphEventType.SingleInstance, graphEvent.Type));
    }

    [Fact]
    public async Task Delta_EventMovedOutOfTheWindow_ListsItUnderRemoved()
    {
        // Arrange
        var moved = _graph.Add("Fabrikam planning", Monday, TimeSpan.FromHours(1));
        var stays = _graph.Add("Contoso review", Monday.AddDays(1), TimeSpan.FromHours(1));
        var round = await RoundAsync();

        // Act
        _graph.Move(moved, Monday.AddDays(200));
        var changes = await FollowAsync(round.DeltaLink);

        // Assert
        Assert.Equal([moved], changes.RemovedIds);
        Assert.Empty(changes.Events);
        Assert.DoesNotContain(stays, changes.RemovedIds);
    }

    [Fact]
    public async Task GetEvent_AfterAMoveOutOfTheWindow_ReturnsTheEventAtItsNewTime()
    {
        // Arrange
        var moved = _graph.Add("Fabrikam planning", Monday, TimeSpan.FromHours(1));
        _graph.Move(moved, Monday.AddDays(200));

        // Act
        var answer = await Client().GetEventAsync(AccessToken, ConnectionId, moved, TestContext.Current.CancellationToken);

        // Assert
        var graphEvent = Assert.IsType<GraphEventAnswer.Found>(answer).Event;
        Assert.Equal(Monday.AddDays(200), graphEvent.StartUtc);
        Assert.Equal(Monday.AddDays(200).AddHours(1), graphEvent.EndUtc);
        Assert.Equal("Fabrikam planning", graphEvent.Subject);
    }

    [Fact]
    public async Task GetEvent_DeletedCancelledOrCurrent_AnswersNotFoundIsCancelledOrTheEvent()
    {
        // Arrange
        var deleted = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var cancelled = _graph.Add("Fabrikam planning", Monday, TimeSpan.FromHours(1));
        var current = _graph.Add("Northwind Traders call", Monday, TimeSpan.FromHours(1));
        _graph.Delete(deleted);
        _graph.Cancel(cancelled);
        _graph.Rename(current, "Northwind Traders review");
        var client = Client();

        // Act
        var gone = await client.GetEventAsync(AccessToken, ConnectionId, deleted, TestContext.Current.CancellationToken);
        var cancelledAnswer = await client.GetEventAsync(AccessToken, ConnectionId, cancelled, TestContext.Current.CancellationToken);
        var currentAnswer = await client.GetEventAsync(AccessToken, ConnectionId, current, TestContext.Current.CancellationToken);
        var unknown = await client.GetEventAsync(AccessToken, ConnectionId, "event-9999", TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphEventAnswer.NotFound>(gone);
        Assert.True(Assert.IsType<GraphEventAnswer.Found>(cancelledAnswer).Event.IsCancelled);
        Assert.Equal("Northwind Traders review", Assert.IsType<GraphEventAnswer.Found>(currentAnswer).Event.Subject);
        Assert.IsType<GraphEventAnswer.NotFound>(unknown);
    }

    [Fact]
    public async Task Delta_NewEventsCancelledMeetingAndMoveToAnotherFolder_ListUpsertsWithTheSameIdsAndOutsideTheWindowARemoval()
    {
        // Arrange
        var cancelled = _graph.Add("Fabrikam planning", Monday, TimeSpan.FromHours(1));
        var filed = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var round = await RoundAsync();

        // Act
        var invitation = _graph.Add("Northwind Traders call", Monday.AddDays(7), TimeSpan.FromHours(1), new FakeEventDetails { Response = "notResponded" });
        var farAway = _graph.Add("Contoso offsite", WindowEnd.AddDays(5), TimeSpan.FromHours(1));
        _graph.Cancel(cancelled);
        _graph.MoveToFolder(filed);
        var changes = await FollowAsync(round.DeltaLink);

        // Assert
        Assert.Equal([cancelled, filed, invitation], changes.Events.Select(graphEvent => graphEvent.Id).Order(StringComparer.Ordinal));
        Assert.True(changes.Events.Single(graphEvent => graphEvent.Id == cancelled).IsCancelled);
        Assert.Equal("notResponded", changes.Events.Single(graphEvent => graphEvent.Id == invitation).Response);
        Assert.Equal([farAway], changes.RemovedIds);
    }

    [Fact]
    public async Task Round_EventInASecondaryCalendar_IsNeverListedButCanBeReadById()
    {
        // Arrange
        var secondary = _graph.Add("Fabrikam private", Monday, TimeSpan.FromHours(1), calendar: "Birthdays");
        var round = await RoundAsync();
        _graph.Rename(secondary, "Fabrikam private, renamed");

        // Act
        var changes = await FollowAsync(round.DeltaLink);
        var read = await Client().GetEventAsync(AccessToken, ConnectionId, secondary, TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(round.Events);
        Assert.Empty(changes.Events);
        Assert.Empty(changes.RemovedIds);
        Assert.IsType<GraphEventAnswer.Found>(read);
    }

    [Theory]
    [InlineData(SeriesShape.MasterAndStubs)]
    [InlineData(SeriesShape.FullOccurrences)]
    [InlineData(SeriesShape.MasterOnly)]
    public async Task Round_WeeklySeriesInTheWindow_IsListedAsItsShapeSaysAndInstancesReturnTheSameOccurrencesInFull(SeriesShape shape)
    {
        // Arrange
        _graph.SeriesShape = shape;
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var expected = _graph.OccurrenceIds(series, WindowStart, WindowEnd);

        // Act
        var round = await RoundAsync();
        var instances = await InstancesAsync(series);

        // Assert
        Assert.Equal(17, expected.Count);
        Assert.Equal(expected, instances.Select(occurrence => occurrence.Id));
        Assert.All(instances, occurrence =>
        {
            Assert.Equal(GraphEventType.Occurrence, occurrence.Type);
            Assert.Equal(series, occurrence.SeriesMasterId);
            Assert.True(occurrence.HasDetails);
            Assert.Equal("Fabrikam weekly", occurrence.Subject);
        });
        var masters = round.Events.Where(graphEvent => graphEvent.Type == GraphEventType.SeriesMaster).ToList();
        var occurrences = round.Events.Where(graphEvent => graphEvent.Type != GraphEventType.SeriesMaster).ToList();
        switch (shape)
        {
            case SeriesShape.MasterAndStubs:
                Assert.Equal("Fabrikam weekly", Assert.Single(masters).Subject);
                Assert.Equal(series, masters[0].Id);
                Assert.Equal(expected, occurrences.Select(occurrence => occurrence.Id));
                Assert.All(occurrences, stub => Assert.False(stub.HasDetails));
                break;
            case SeriesShape.FullOccurrences:
                Assert.Empty(masters);
                Assert.Equal(expected, occurrences.Select(occurrence => occurrence.Id));
                Assert.All(occurrences, occurrence => Assert.Equal("Fabrikam weekly", occurrence.Subject));
                break;
            case SeriesShape.MasterOnly:
                Assert.Equal(series, Assert.Single(round.Events).Id);
                break;
            default:
                throw new System.Diagnostics.UnreachableException();
        }

        Assert.All(occurrences, listed =>
        {
            var full = instances.Single(occurrence => occurrence.Id == listed.Id);
            Assert.Equal((full.StartUtc, full.EndUtc), (listed.StartUtc, listed.EndUtc));
        });
    }

    [Fact]
    public async Task Round_MasterAndStubs_AStubCarriesOnlyItsIdTypeSeriesAndTimesAndTheMasterMayBeOnALaterPage()
    {
        // Arrange
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        for (var i = 0; i < 90; i++)
        {
            _graph.Add($"Contoso review {i:000}", Monday.AddHours(i), TimeSpan.FromMinutes(30));
        }

        using var httpClient = new HttpClient(_graph.CreateHandler());
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{FakeGraphCalendar.BaseUrl}me/calendarView/delta?startDateTime=2026-12-03T00:00:00Z&endDateTime=2027-04-02T00:00:00Z");
        request.Headers.TryAddWithoutValidation("Prefer", ["IdType=\"ImmutableId\"", "outlook.timezone=\"UTC\"", "odata.maxpagesize=100"]);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);

        // Act
        using var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var round = await RoundAsync();

        // Assert
        var stub = body.RootElement.GetProperty("value").EnumerateArray().First(item => item.GetProperty("id").GetString()!.StartsWith(series, StringComparison.Ordinal));
        Assert.Equal(["id", "type", "seriesMasterId", "start", "end"], stub.EnumerateObject().Select(member => member.Name));
        Assert.DoesNotContain(round.Pages[0].Events, graphEvent => graphEvent.Type == GraphEventType.SeriesMaster);
        Assert.Contains(round.Pages[1].Events, graphEvent => graphEvent.Type == GraphEventType.SeriesMaster);
    }

    [Theory]
    [InlineData(SeriesShape.MasterAndStubs, false, true, 0)]
    [InlineData(SeriesShape.MasterAndStubs, true, true, 17)]
    [InlineData(SeriesShape.FullOccurrences, false, false, 17)]
    [InlineData(SeriesShape.MasterOnly, true, true, 0)]
    public async Task Delta_SeriesRenamedAsAWhole_ListsTheMasterAndWithTheSwitchItsOccurrences(SeriesShape shape, bool listsOccurrences, bool expectMaster, int expectedOccurrences)
    {
        // Arrange
        _graph.SeriesShape = shape;
        _graph.SeriesChangeListsOccurrences = listsOccurrences;
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var round = await RoundAsync();

        // Act
        _graph.Rename(series, "Fabrikam weekly, renamed");
        var changes = await FollowAsync(round.DeltaLink);
        var instances = await InstancesAsync(series);

        // Assert
        Assert.Equal(expectMaster, changes.Events.Any(graphEvent => graphEvent.Id == series && graphEvent.Type == GraphEventType.SeriesMaster && graphEvent.Subject == "Fabrikam weekly, renamed"));
        Assert.Equal(expectedOccurrences, changes.Events.Count(graphEvent => graphEvent.SeriesMasterId == series));
        Assert.Empty(changes.RemovedIds);
        Assert.All(instances, occurrence => Assert.Equal("Fabrikam weekly, renamed", occurrence.Subject));
    }

    [Theory]
    [InlineData(SeriesShape.MasterAndStubs, false, 18)]
    [InlineData(SeriesShape.MasterAndStubs, true, 1)]
    [InlineData(SeriesShape.FullOccurrences, false, 18)]
    [InlineData(SeriesShape.MasterOnly, false, 1)]
    public async Task Delta_SeriesDeleted_RemovesEveryOccurrenceAndTheMasterOrWithTheSwitchTheMasterAlone(SeriesShape shape, bool masterOnly, int expectedRemovals)
    {
        // Arrange
        _graph.SeriesShape = shape;
        _graph.SeriesDeletionRemovesMasterOnly = masterOnly;
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var occurrences = _graph.OccurrenceIds(series, WindowStart, WindowEnd);
        var round = await RoundAsync();

        // Act
        _graph.Delete(series);
        var changes = await FollowAsync(round.DeltaLink);
        var instances = await Client().ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);
        var occurrence = await Client().GetEventAsync(AccessToken, ConnectionId, occurrences[0], TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedRemovals, changes.RemovedIds.Count);
        Assert.Contains(series, changes.RemovedIds);
        Assert.Equal(expectedRemovals == 1 ? [] : occurrences, changes.RemovedIds.Where(id => id != series));
        Assert.Empty(changes.Events);
        Assert.IsType<GraphInstancesAnswer.NotFound>(instances);
        Assert.IsType<GraphEventAnswer.NotFound>(occurrence);
    }

    [Theory]
    [InlineData(SeriesShape.MasterAndStubs)]
    [InlineData(SeriesShape.FullOccurrences)]
    [InlineData(SeriesShape.MasterOnly)]
    public async Task Delta_OneOccurrenceMovedOneCancelledOneDeleted_ListsEachAsItsShapeSaysAndInstancesFollow(SeriesShape shape)
    {
        // Arrange
        _graph.SeriesShape = shape;
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var (moved, cancelled, deleted) = (FakeGraphCalendar.OccurrenceId(series, 6), FakeGraphCalendar.OccurrenceId(series, 7), FakeGraphCalendar.OccurrenceId(series, 8));
        var round = await RoundAsync();
        var newStart = SeriesStart.AddDays(42).AddHours(2);

        // Act
        _graph.Move(moved, newStart);
        _graph.Cancel(cancelled);
        _graph.Delete(deleted);
        var changes = await FollowAsync(round.DeltaLink);
        var instances = await InstancesAsync(series);
        var deletedRead = await Client().GetEventAsync(AccessToken, ConnectionId, deleted, TestContext.Current.CancellationToken);

        // Assert
        if (shape == SeriesShape.MasterOnly)
        {
            Assert.Equal(series, Assert.Single(changes.Events).Id);
            Assert.Empty(changes.RemovedIds);
        }
        else
        {
            Assert.Equal(newStart, changes.Events.Single(graphEvent => graphEvent.Id == moved).StartUtc);
            Assert.Equal(GraphEventType.Exception, changes.Events.Single(graphEvent => graphEvent.Id == moved).Type);
            Assert.True(changes.Events.Single(graphEvent => graphEvent.Id == cancelled).IsCancelled);
            Assert.Equal([deleted], changes.RemovedIds);
        }

        Assert.Equal(16, instances.Count);
        Assert.Equal(newStart, instances.Single(occurrence => occurrence.Id == moved).StartUtc);
        Assert.True(instances.Single(occurrence => occurrence.Id == cancelled).IsCancelled);
        Assert.DoesNotContain(instances, occurrence => occurrence.Id == deleted);
        Assert.IsType<GraphEventAnswer.NotFound>(deletedRead);
    }

    [Theory]
    [InlineData(SeriesShape.MasterAndStubs)]
    [InlineData(SeriesShape.FullOccurrences)]
    public async Task Delta_ThisAndFollowing_RemovesTheOldOccurrencesFromTheSplitAndListsTheNewSeriesWithNewIds(SeriesShape shape)
    {
        // Arrange
        _graph.SeriesShape = shape;
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var before = _graph.OccurrenceIds(series, WindowStart, WindowEnd);
        var round = await RoundAsync();

        // Act
        var newSeries = _graph.SplitSeries(FakeGraphCalendar.OccurrenceId(series, 10), details => details with { Subject = "Fabrikam weekly, new time" }, SeriesStart.AddDays(70).AddHours(1));
        var changes = await FollowAsync(round.DeltaLink);
        var oldInstances = await InstancesAsync(series);
        var newInstances = await InstancesAsync(newSeries);

        // Assert
        Assert.Equal(before.Where(id => string.CompareOrdinal(id, FakeGraphCalendar.OccurrenceId(series, 10)) >= 0), changes.RemovedIds);
        Assert.Equal(before.Where(id => string.CompareOrdinal(id, FakeGraphCalendar.OccurrenceId(series, 10)) < 0), oldInstances.Select(occurrence => occurrence.Id));
        Assert.Equal(11, newInstances.Count);
        Assert.All(newInstances, occurrence =>
        {
            Assert.Equal("Fabrikam weekly, new time", occurrence.Subject);
            Assert.DoesNotContain(occurrence.Id, before);
        });
        Assert.Equal(newInstances.Select(occurrence => occurrence.Id), changes.Events.Where(graphEvent => graphEvent.SeriesMasterId == newSeries).Select(graphEvent => graphEvent.Id));
    }

    [Fact]
    public async Task ListInstances_DailySeriesOf150_FollowsItsPagesOf100()
    {
        // Arrange
        var series = _graph.AddSeries("Contoso daily", Monday, TimeSpan.FromMinutes(15), count: 150, interval: TimeSpan.FromDays(1));
        var client = Client();

        // Act
        var first = Assert.IsType<GraphInstancesAnswer.Page>(await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd.AddDays(60), nextLink: null, TestContext.Current.CancellationToken));
        var second = Assert.IsType<GraphInstancesAnswer.Page>(await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd.AddDays(60), first.NextLink, TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(100, first.Events.Count);
        Assert.Equal(50, second.Events.Count);
        Assert.Null(second.NextLink);
        Assert.Equal(150, first.Events.Concat(second.Events).Select(occurrence => occurrence.Id).Distinct().Count());
    }

    [Fact]
    public async Task ListInstances_DeletedSeriesSingleEventOrOccurrence_AnswersNotFound()
    {
        // Arrange
        var deleted = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var series = _graph.AddSeries("Contoso weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var single = _graph.Add("Northwind Traders call", Monday, TimeSpan.FromHours(1));
        _graph.Delete(deleted);
        var client = Client();

        // Act
        GraphInstancesAnswer[] answers =
        [
            await client.ListInstancesAsync(AccessToken, ConnectionId, deleted, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken),
            await client.ListInstancesAsync(AccessToken, ConnectionId, single, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken),
            await client.ListInstancesAsync(AccessToken, ConnectionId, FakeGraphCalendar.OccurrenceId(series, 5), WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken),
        ];

        // Assert
        Assert.All(answers, answer => Assert.IsType<GraphInstancesAnswer.NotFound>(answer));
    }

    [Fact]
    public async Task Delta_ReplayAndDuplicate_ListTheLastPageAgainAndOneEventTwice()
    {
        // Arrange
        var first = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var round = await RoundAsync();
        var second = _graph.Add("Fabrikam planning", Monday.AddDays(1), TimeSpan.FromHours(1));

        // Act
        _graph.FailNext(GraphFault.Replay, GraphCall.Delta);
        var replayed = await FollowAsync(round.DeltaLink);
        _graph.Rename(second, "Fabrikam planning, renamed");
        _graph.FailNext(GraphFault.Duplicate, GraphCall.Delta);
        var duplicated = await FollowAsync(replayed.DeltaLink);

        // Assert
        Assert.Equal([first, second], replayed.Events.Select(graphEvent => graphEvent.Id));
        Assert.Equal([second, second], duplicated.Events.Select(graphEvent => graphEvent.Id));
    }

    [Fact]
    public async Task Delta_ScriptedRejectionsAndAnUnknownToken_AreAnsweredAsGraphDoes()
    {
        // Arrange
        _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var round = await RoundAsync();
        var client = Client();
        _graph.FailNext(GraphFault.Gone, GraphCall.Delta);
        _graph.FailNext(GraphFault.SyncStateNotFound, GraphCall.Delta);

        // Act
        var gone = await client.FollowAsync(AccessToken, ConnectionId, round.DeltaLink, TestContext.Current.CancellationToken);
        var notFound = await client.FollowAsync(AccessToken, ConnectionId, round.DeltaLink, TestContext.Current.CancellationToken);
        var unknown = await client.FollowAsync(AccessToken, ConnectionId, Link($"{FakeGraphCalendar.BaseUrl}me/calendarView/delta?$deltatoken=state-999999"), TestContext.Current.CancellationToken);
        var stillValid = await client.FollowAsync(AccessToken, ConnectionId, round.DeltaLink, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(410, "resyncRequired"), gone);
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(400, "syncStateNotFound"), notFound);
        Assert.Equal(new GraphDeltaAnswer.SyncStateRejected(400, "syncStateNotFound"), unknown);
        Assert.IsType<GraphDeltaAnswer.Page>(stillValid);
    }

    [Fact]
    public async Task Gone_ScriptedForAnyRequest_CarriesALocationWithAnEmptyDeltaToken()
    {
        // Arrange
        using var httpClient = new HttpClient(_graph.CreateHandler());
        using var request = PreferredRequest($"{FakeGraphCalendar.BaseUrl}me/calendarView/delta?$deltatoken=state-000001");
        _graph.FailNext(GraphFault.Gone);

        // Act
        using var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.EndsWith("$deltatoken=", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryCall_ScriptedFaults_GiveTheirAnswerClasses()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        var client = Client();
        _graph.FailNext(GraphFault.Unauthorized, GraphCall.Delta);
        _graph.FailNext(GraphFault.Forbidden, GraphCall.Instances);
        _graph.FailNext(GraphFault.Throttled(TimeSpan.FromSeconds(30)), GraphCall.Event);
        _graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Event);
        _graph.FailNext(GraphFault.Unreadable, GraphCall.Delta);
        _graph.FailNext(GraphFault.NotFound, GraphCall.Event);
        _graph.FailNext(GraphFault.BadRequest, GraphCall.Instances);

        // Act
        var unauthorized = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var forbidden = await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);
        var throttled = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        var unavailable = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        var unreadable = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        var notFound = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);
        var refused = await client.ListInstancesAsync(AccessToken, ConnectionId, series, WindowStart, WindowEnd, nextLink: null, TestContext.Current.CancellationToken);
        var found = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.Unauthorized>(unauthorized);
        Assert.Equal(new GraphInstancesAnswer.Forbidden("ErrorAccessDenied"), forbidden);
        Assert.Equal(new GraphEventAnswer.Throttled(TimeSpan.FromSeconds(30)), throttled);
        Assert.Equal(new GraphEventAnswer.Unavailable("HTTP 503"), unavailable);
        Assert.IsType<GraphDeltaAnswer.Unavailable>(unreadable);
        Assert.IsType<GraphEventAnswer.NotFound>(notFound);
        Assert.Equal(new GraphInstancesAnswer.Refused(400, "ErrorInvalidRequest"), refused);
        Assert.IsType<GraphEventAnswer.Found>(found);
    }

    [Fact]
    public async Task Timeout_Scripted_HoldsTheRequestUntilTheClientGivesUp()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        var client = new GraphCalendarClient(new HttpClient(_graph.CreateHandler()) { BaseAddress = GraphCalendarApi.BaseAddress, Timeout = TimeSpan.FromMilliseconds(200) }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);
        _graph.FailNext(GraphFault.Timeout);

        // Act
        var answer = await client.GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GraphEventAnswer.Unavailable("no answer (TaskCanceledException)"), answer);
        Assert.Equal(0, Assert.Single(_graph.Requests).Status);
    }

    [Theory]
    [InlineData(new[] { "outlook.timezone=\"UTC\"" }, "", "no Prefer IdType=\"ImmutableId\"")]
    [InlineData(new[] { "IdType=\"ImmutableId\"" }, "", "no Prefer outlook.timezone=\"UTC\"")]
    [InlineData(new[] { "IdType=\"ImmutableId\", outlook.timezone=\"UTC\"" }, "&$select=subject", "$select")]
    public async Task AnyRequest_MissingAPreferValueOrWithSelect_IsAnswered400AndRecorded(string[] preferences, string extraQuery, string rejection)
    {
        // Arrange
        using var httpClient = new HttpClient(_graph.CreateHandler());
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{FakeGraphCalendar.BaseUrl}me/calendarView/delta?startDateTime=2026-12-03T00:00:00Z&endDateTime=2027-04-02T00:00:00Z{extraQuery}");
        request.Headers.TryAddWithoutValidation("Prefer", preferences);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);

        // Act
        using var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(rejection, Assert.Single(_graph.RejectedRequests).Rejection);
    }

    [Fact]
    public async Task AnyRequest_BothPreferValuesInOneHeader_IsAccepted()
    {
        // Arrange
        using var httpClient = new HttpClient(_graph.CreateHandler());
        using var request = PreferredRequest($"{FakeGraphCalendar.BaseUrl}me/calendarView/delta?startDateTime=2026-12-03T00:00:00Z&endDateTime=2027-04-02T00:00:00Z", combined: true);

        // Act
        using var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(_graph.RejectedRequests);
    }

    // The delta takes the window, $deltatoken and $skiptoken and nothing else (research, section 1).
    [Theory]
    [InlineData("&$top=5")]
    [InlineData("&$filter=isCancelled%20eq%20false")]
    [InlineData("&$orderby=start/dateTime")]
    [InlineData("&$expand=attachments")]
    [InlineData("&$search=Contoso")]
    [InlineData("&$skip=10")]
    [InlineData("&timeZone=UTC")]
    public async Task Delta_QueryOptionBeyondTheWindowAndTokens_IsAnswered400(string extraQuery)
    {
        // Arrange
        using var httpClient = new HttpClient(_graph.CreateHandler());
        using var request = PreferredRequest($"{FakeGraphCalendar.BaseUrl}me/calendarView/delta?startDateTime=2026-12-03T00:00:00Z&endDateTime=2027-04-02T00:00:00Z{extraQuery}");

        // Act
        using var response = await httpClient.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // Graph guarantees no order: whether the master comes before or after its occurrences, a round read to its end
    // gives the same series.
    [Theory]
    [InlineData(SeriesShape.MasterAndStubs)]
    [InlineData(SeriesShape.MasterOnly)]
    public async Task Round_SeriesMasterFirstOrLast_ReadsTheSameSeries(SeriesShape shape)
    {
        // Arrange
        _graph.SeriesShape = shape;
        var series = _graph.AddSeries("Fabrikam weekly", SeriesStart, TimeSpan.FromHours(1), count: 30);
        _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));

        // Act
        var last = await RoundAsync();
        _graph.SeriesMasterFirst = true;
        var first = await RoundAsync();
        _graph.SeriesChangeListsOccurrences = true;
        _graph.Rename(series, "Fabrikam weekly, renamed");
        var changes = await FollowAsync(first.DeltaLink);

        // Assert
        Assert.Equal(GraphEventType.SeriesMaster, first.Events[0].Type);
        Assert.Equal(GraphEventType.SeriesMaster, last.Events[^1].Type);
        Assert.Equal(Describe(last.Events), Describe(first.Events));
        Assert.Equal(GraphEventType.SeriesMaster, changes.Events[0].Type);
    }

    [Fact]
    public async Task AnyRequest_TokenTheFakeDoesNotAccept_IsAnswered401()
    {
        // Arrange
        _graph.AcceptsToken = token => token == "synthetic-access-token-2";

        // Act
        var answer = await Client().StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GraphDeltaAnswer.Unauthorized>(answer);
    }

    [Fact]
    public async Task Requests_TwoMailboxesOnTheFakeClock_AreRecordedWithTheirTimeAndMailbox()
    {
        // Arrange
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));
        _graph.Clock = clock;
        _graph.MailboxOfToken = token => token == AccessToken ? FakeGraphCalendar.DefaultMailboxName : "robin@example.com";
        _graph.Mailbox("robin@example.com").Add("Fabrikam planning", Monday, TimeSpan.FromHours(1));
        var client = Client();

        // Act
        var alex = await RoundAsync();
        clock.Advance(TimeSpan.FromSeconds(30));
        var robin = await client.StartRoundAsync("synthetic-access-token-2", ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(alex.Events);
        Assert.Single(Assert.IsType<GraphDeltaAnswer.Page>(robin).Events);
        Assert.Equal(
            [(FakeGraphCalendar.DefaultMailboxName, clock.Start), ("robin@example.com", clock.Start.AddSeconds(30))],
            _graph.Requests.Select(request => (request.Mailbox, request.At)));
        Assert.Equal(1, _graph.HighestInFlight("robin@example.com"));
    }

    [Fact]
    public async Task GetEvent_GrantWithoutBodies_ReturnsTheEventWithoutABody()
    {
        // Arrange
        var single = _graph.Add("Contoso review", Monday, TimeSpan.FromHours(1));
        _graph.SendsBody = false;

        // Act
        var answer = await Client().GetEventAsync(AccessToken, ConnectionId, single, TestContext.Current.CancellationToken);

        // Assert
        var graphEvent = Assert.IsType<GraphEventAnswer.Found>(answer).Event;
        Assert.Null(graphEvent.BodyContent);
        Assert.Equal("Contoso review", graphEvent.Subject);
    }

    private static List<(string Id, GraphEventType Type, string? SeriesMasterId, DateTime StartUtc, bool HasDetails)> Describe(IEnumerable<GraphEvent> events) =>
        [.. events.Select(graphEvent => (graphEvent.Id, graphEvent.Type, graphEvent.SeriesMasterId, graphEvent.StartUtc, graphEvent.HasDetails)).OrderBy(entry => entry.Id, StringComparer.Ordinal)];

    private static GraphLink Link(string value) => GraphLink.TryCreate(value, out var link) ? link : throw new ArgumentException("Not a link.", nameof(value));

    private GraphCalendarClient Client() =>
        new(new HttpClient(_graph.CreateHandler()) { BaseAddress = GraphCalendarApi.BaseAddress }, new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance);

    private static HttpRequestMessage PreferredRequest(string address, bool combined = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("Prefer", combined ? ["IdType=\"ImmutableId\", outlook.timezone=\"UTC\""] : ["IdType=\"ImmutableId\"", "outlook.timezone=\"UTC\""]);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);
        return request;
    }

    private async Task<Round> RoundAsync()
    {
        var client = Client();
        var pages = new List<GraphDeltaAnswer.Page>();
        var answer = await client.StartRoundAsync(AccessToken, ConnectionId, WindowStart, WindowEnd, TestContext.Current.CancellationToken);
        while (true)
        {
            var page = Assert.IsType<GraphDeltaAnswer.Page>(answer);
            pages.Add(page);
            if (page.DeltaLink is { } deltaLink)
            {
                return new Round(pages, deltaLink);
            }

            answer = await client.FollowAsync(AccessToken, ConnectionId, page.NextLink!, TestContext.Current.CancellationToken);
        }
    }

    private async Task<Round> FollowAsync(GraphLink deltaLink)
    {
        var client = Client();
        var pages = new List<GraphDeltaAnswer.Page>();
        var link = deltaLink;
        while (true)
        {
            var page = Assert.IsType<GraphDeltaAnswer.Page>(await client.FollowAsync(AccessToken, ConnectionId, link, TestContext.Current.CancellationToken));
            pages.Add(page);
            if (page.DeltaLink is { } next)
            {
                return new Round(pages, next);
            }

            link = page.NextLink!;
        }
    }

    private async Task<List<GraphEvent>> InstancesAsync(string seriesId)
    {
        var client = Client();
        var events = new List<GraphEvent>();
        GraphLink? nextLink = null;
        do
        {
            var page = Assert.IsType<GraphInstancesAnswer.Page>(await client.ListInstancesAsync(AccessToken, ConnectionId, seriesId, WindowStart, WindowEnd, nextLink, TestContext.Current.CancellationToken));
            events.AddRange(page.Events);
            nextLink = page.NextLink;
        }
        while (nextLink is not null);

        return events;
    }

    private sealed record Round(IReadOnlyList<GraphDeltaAnswer.Page> Pages, GraphLink DeltaLink)
    {
        public IReadOnlyList<GraphEvent> Events => [.. Pages.SelectMany(page => page.Events)];

        public IReadOnlyList<string> RemovedIds => [.. Pages.SelectMany(page => page.RemovedIds)];
    }
}
