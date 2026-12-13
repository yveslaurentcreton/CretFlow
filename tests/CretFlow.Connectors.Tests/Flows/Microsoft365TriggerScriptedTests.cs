using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using CretFlow.Connectors.Microsoft365.Graph;

namespace CretFlow.Connectors.Tests.Flows;

// The trigger against a scripted Graph, for answers the fake Graph does not give: throttling without end against the
// run's budget (REQ-045), with a context that counts the waits instead of waiting, and an event that changes between
// two pages of one read.
public sealed class Microsoft365TriggerScriptedTests
{
    [Fact]
    public async Task ReadAsync_EventListedOnOnePageAndRemovedOnTheNext_TheLastEntryCountsAndTheRemovalIsConfirmed()
    {
        // Arrange
        Assert.True(GraphLink.TryCreate("https://graph.microsoft.com/v1.0/me/calendarView/delta?$skiptoken=synthetic-1", out var next));
        Assert.True(GraphLink.TryCreate("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=synthetic-2", out var delta));
        var start = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
        var listed = new GraphEvent { Id = "synthetic-single-1", Type = GraphEventType.SingleInstance, StartUtc = start, EndUtc = start.AddHours(1), Subject = "Contoso review", ShowAs = "busy" };
        var graph = new TwoPages(new GraphDeltaAnswer.Page([listed], [], next, null), new GraphDeltaAnswer.Page([], [listed.Id], null, delta));
        var trigger = new Microsoft365CalendarChangesNodeType(graph);
        var context = new CountingContext { Linked = [listed.Id] };
        using var settings = JsonDocument.Parse("""{"daysBack":7,"daysAhead":120,"intervalMinutes":2}""");

        // Act
        var result = await trigger.ReadAsync(new TriggerRequest(Guid.Empty, settings.RootElement, null, ReadMode.Ordinary), context, TestContext.Current.CancellationToken);

        // Assert
        var batch = Assert.IsType<TriggerResult.Read>(result).Batch;
        Assert.Equal([new SourceRemoval(listed.Id)], batch.Items);
        Assert.Equal([listed.Id], graph.EventReads);
    }

    [Fact]
    public async Task ReadAsync_GraphThrottlesWithAZeroRetryAfterWithoutEnd_SpendsTheBudgetAndStops()
    {
        // Arrange
        // Retry-After: 0 is a valid answer; repeated, a node that waits nothing would ask again without end.
        var trigger = new Microsoft365CalendarChangesNodeType(new AlwaysThrottled(TimeSpan.Zero));
        var context = new CountingContext();
        using var settings = JsonDocument.Parse("""{"daysBack":7,"daysAhead":120,"intervalMinutes":2}""");

        // Act
        var result = await trigger.ReadAsync(new TriggerRequest(Guid.Empty, settings.RootElement, null, ReadMode.Ordinary), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new TriggerResult.Stop(StopReason.ThrottleBudgetSpent), result);
        Assert.All(context.Waits, wait => Assert.True(wait >= TimeSpan.FromSeconds(1)));
        Assert.InRange(context.Waits.Count, 1, 300);
    }

    // Answers every request with 429 and the given Retry-After.
    private sealed class AlwaysThrottled(TimeSpan retryAfter) : IGraphCalendarClient
    {
        private int _requests;

        public Task<GraphDeltaAnswer> StartRoundAsync(string accessToken, Guid connectionId, DateTime windowStartUtc, DateTime windowEndUtc, CancellationToken cancellationToken) =>
            Task.FromResult<GraphDeltaAnswer>(Throttled());

        public Task<GraphDeltaAnswer> FollowAsync(string accessToken, Guid connectionId, GraphLink nextOrDeltaLink, CancellationToken cancellationToken) =>
            Task.FromResult<GraphDeltaAnswer>(Throttled());

        public Task<GraphEventAnswer> GetEventAsync(string accessToken, Guid connectionId, string eventId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No event is read in this test.");

        public Task<GraphInstancesAnswer> ListInstancesAsync(string accessToken, Guid connectionId, string seriesMasterId, DateTime windowStartUtc, DateTime windowEndUtc, GraphLink? nextLink, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No series is read in this test.");

        // A bound for the test itself, so that a node that never stops fails here instead of hanging.
        private GraphDeltaAnswer.Throttled Throttled() =>
            ++_requests > 10_000 ? throw new InvalidOperationException("The trigger asked again without end.") : new GraphDeltaAnswer.Throttled(retryAfter);
    }

    // A round of two pages; every event read by id is gone.
    private sealed class TwoPages(GraphDeltaAnswer.Page first, GraphDeltaAnswer.Page second) : IGraphCalendarClient
    {
        public List<string> EventReads { get; } = [];

        public Task<GraphDeltaAnswer> StartRoundAsync(string accessToken, Guid connectionId, DateTime windowStartUtc, DateTime windowEndUtc, CancellationToken cancellationToken) =>
            Task.FromResult<GraphDeltaAnswer>(first);

        public Task<GraphDeltaAnswer> FollowAsync(string accessToken, Guid connectionId, GraphLink nextOrDeltaLink, CancellationToken cancellationToken) =>
            Task.FromResult<GraphDeltaAnswer>(second);

        public Task<GraphEventAnswer> GetEventAsync(string accessToken, Guid connectionId, string eventId, CancellationToken cancellationToken)
        {
            EventReads.Add(eventId);
            return Task.FromResult<GraphEventAnswer>(new GraphEventAnswer.NotFound());
        }

        public Task<GraphInstancesAnswer> ListInstancesAsync(string accessToken, Guid connectionId, string seriesMasterId, DateTime windowStartUtc, DateTime windowEndUtc, GraphLink? nextLink, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No series is read in this test.");
    }

    // The run's budget of 5 minutes, spent without waiting.
    private sealed class CountingContext : INodeRunContext
    {
        private TimeSpan _budgetLeft = TimeSpan.FromMinutes(5);

        public IReadOnlyList<string> Linked { get; init; } = [];

        public List<TimeSpan> Waits { get; } = [];

        public Guid FlowId { get; } = Guid.Empty;

        public IAccessTokenSource Tokens { get; } = new OneToken();

        public TimeProvider Time { get; } = new FixedTime();

        public Task<bool> WaitForThrottleAsync(TimeSpan wait, CancellationToken cancellationToken)
        {
            if (wait > _budgetLeft)
            {
                return Task.FromResult(false);
            }

            _budgetLeft -= wait;
            Waits.Add(wait);
            return Task.FromResult(true);
        }

        public Task<bool> HasActiveLinkAsync(string sourceKey, CancellationToken cancellationToken) => Task.FromResult(Linked.Contains(sourceKey));

        public Task<IReadOnlyList<string>> ActiveSourceKeysOfSeriesAsync(string seriesId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public void ReportRead(int count)
        {
        }
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
    }

    private sealed class OneToken : IAccessTokenSource
    {
        public Task<AccessTokenResult> GetAccessTokenAsync(Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<AccessTokenResult>(new AccessTokenResult.Issued("synthetic-access-token", DateTimeOffset.MaxValue));

        public Task<AccessTokenResult> GetFreshAccessTokenAsync(Guid connectionId, string refusedAccessToken, CancellationToken cancellationToken) =>
            GetAccessTokenAsync(connectionId, cancellationToken);
    }
}
