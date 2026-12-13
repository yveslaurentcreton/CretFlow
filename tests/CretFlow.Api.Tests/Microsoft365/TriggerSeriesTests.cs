using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Microsoft365;

// Recurring series through the Microsoft 365 trigger (REQ-020, REQ-022, REQ-023): whatever the delta lists for a series
// (each SeriesShape of the fake, the master before or after its occurrences), the trigger reads the series' instances
// and the action receives the same items. A series master never reaches the action.
public sealed class TriggerSeriesTests
{
    // A weekly series that started five weeks before today: occurrence 4 is the first in the window (7 days back).
    private static readonly DateTime FirstStart = TriggerWorld.Today.AddDays(-35).AddHours(9);
    private static readonly DateTime WindowStart = TriggerWorld.Today.AddDays(-7);
    private static readonly DateTime WindowEnd = TriggerWorld.Today.AddDays(120);

    public static TheoryData<SeriesShape, bool> ShapesAndOrders => new()
    {
        { SeriesShape.MasterAndStubs, false },
        { SeriesShape.MasterAndStubs, true },
        { SeriesShape.FullOccurrences, false },
        { SeriesShape.FullOccurrences, true },
        { SeriesShape.MasterOnly, false },
        { SeriesShape.MasterOnly, true },
    };

    public static TheoryData<SeriesShape, bool, bool> ShapesOrdersAndSwitch
    {
        get
        {
            var data = new TheoryData<SeriesShape, bool, bool>();
            foreach (var shape in Enum.GetValues<SeriesShape>())
            {
                foreach (var masterFirst in new[] { false, true })
                {
                    data.Add(shape, masterFirst, false);
                    data.Add(shape, masterFirst, true);
                }
            }

            return data;
        }
    }

    [Fact]
    public async Task Read_WeeklySeriesWithOneMovedAndOneCancelledOccurrence_UpsertsEachRemainingOccurrenceAndRemovesTheCancelledOne()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var series = world.Graph.AddSeries("Fabrikam weekly", FirstStart, TimeSpan.FromHours(1), count: 30);
        var moved = FakeGraphCalendar.OccurrenceId(series, 6);
        var cancelled = FakeGraphCalendar.OccurrenceId(series, 7);
        var newStart = Start(6).AddHours(2);
        world.Graph.Move(moved, newStart);
        world.Graph.Delete(cancelled);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));
        world.Graph.Cancel(FakeGraphCalendar.OccurrenceId(series, 8));
        var afterCancellation = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var remaining = world.Graph.OccurrenceIds(series, WindowStart, WindowEnd);
        Assert.DoesNotContain(cancelled, remaining);
        Assert.Equal(remaining.Order(StringComparer.Ordinal), requests.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(requests, request => Assert.Equal("Fabrikam weekly", request.Event!.Title));
        Assert.Equal(newStart, requests.Single(request => request.SourceKey == moved).Event!.Start.Utc);
        var removal = Assert.Single(afterCancellation);
        Assert.Equal(FakeGraphCalendar.OccurrenceId(series, 8), removal.SourceKey);
        Assert.True(removal.IsRemoval());
    }

    [Theory]
    [MemberData(nameof(ShapesAndOrders))]
    public async Task Read_FirstReadOfASeriesThatStartedBeforeTheWindow_UpsertsEachOccurrenceInTheWindowWithTheSeriesSubjectAndNoMaster(SeriesShape shape, bool masterFirst)
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.SeriesShape = shape;
        world.Graph.SeriesMasterFirst = masterFirst;
        var series = world.Graph.AddSeries("Fabrikam weekly", FirstStart, TimeSpan.FromHours(1), count: 30);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var expected = world.Graph.OccurrenceIds(series, WindowStart, WindowEnd);
        Assert.Equal(FakeGraphCalendar.OccurrenceId(series, 4), expected[0]);
        Assert.Equal(expected.Order(StringComparer.Ordinal), requests.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(requests, request =>
        {
            Assert.True(request.IsCreation());
            Assert.Equal("Fabrikam weekly", request.Event!.Title);
            Assert.Equal("Contoso office", request.Event.Location);
        });
        Assert.Equal(expected.Order(StringComparer.Ordinal), (await world.ActiveLinkKeysAsync(series)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ShapesOrdersAndSwitch))]
    public async Task Read_SeriesRenamedAsAWhole_UpdatesEveryLinkedOccurrenceWithTheNewSubject(SeriesShape shape, bool masterFirst, bool listsOccurrences)
    {
        // Arrange
        using var world = await SeriesWorldAsync(shape, masterFirst);
        var series = world.Graph.AddSeries("Fabrikam weekly", FirstStart, TimeSpan.FromHours(1), count: 30);
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var linked = await world.ActiveLinkKeysAsync(series);
        world.Graph.SeriesChangeListsOccurrences = listsOccurrences;
        world.Graph.Rename(series, "Fabrikam weekly review");

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Equal(linked.Order(StringComparer.Ordinal), requests.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(requests, request =>
        {
            Assert.True(request.IsUpdate());
            Assert.Equal("Fabrikam weekly review", request.Event!.Title);
        });
    }

    [Theory]
    [MemberData(nameof(ShapesAndOrders))]
    public async Task Read_OneOccurrenceMovedAndOneCancelled_UpdatesTheMovedOneAndRemovesTheCancelledOne(SeriesShape shape, bool masterFirst)
    {
        // Arrange
        using var world = await SeriesWorldAsync(shape, masterFirst);
        var series = world.Graph.AddSeries("Fabrikam weekly", FirstStart, TimeSpan.FromHours(1), count: 30);
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var moved = FakeGraphCalendar.OccurrenceId(series, 6);
        var cancelled = FakeGraphCalendar.OccurrenceId(series, 7);
        var newStart = Start(6).AddHours(2);
        world.Graph.Move(moved, newStart);
        world.Graph.Cancel(cancelled);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Equal([moved, cancelled], requests.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        var update = requests.Single(request => request.SourceKey == moved);
        Assert.True(update.IsUpdate());
        Assert.Equal(newStart, update.Event!.Start.Utc);
        Assert.True(requests.Single(request => request.SourceKey == cancelled).IsRemoval());
        Assert.DoesNotContain(cancelled, await world.ActiveLinkKeysAsync(series));
    }

    [Theory]
    [MemberData(nameof(ShapesAndOrders))]
    public async Task Read_ThisAndFollowing_RemovesTheOldOccurrencesAfterTheSplitAndCreatesTheNewSeries(SeriesShape shape, bool masterFirst)
    {
        // Arrange
        using var world = await SeriesWorldAsync(shape, masterFirst);
        var series = world.Graph.AddSeries("Fabrikam weekly", FirstStart, TimeSpan.FromHours(1), count: 30);
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var linkedBefore = await world.ActiveLinkKeysAsync(series);
        var newSeries = world.Graph.SplitSeries(FakeGraphCalendar.OccurrenceId(series, 8), details => details with { Subject = "Fabrikam weekly, new format" });

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var kept = world.Graph.OccurrenceIds(series, WindowStart, WindowEnd);
        var created = world.Graph.OccurrenceIds(newSeries, WindowStart, WindowEnd);
        Assert.NotEmpty(created);
        Assert.Equal(linkedBefore.Except(kept).Order(StringComparer.Ordinal), requests.Where(request => request.IsRemoval()).Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.Equal(created.Order(StringComparer.Ordinal), requests.Where(request => request.IsCreation()).Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(requests.Where(request => request.IsCreation()), request => Assert.Equal("Fabrikam weekly, new format", request.Event!.Title));
        Assert.DoesNotContain(requests, request => request.IsUpdate());
        Assert.Equal(kept.Order(StringComparer.Ordinal), (await world.ActiveLinkKeysAsync(series)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ShapesOrdersAndSwitch))]
    public async Task Read_SeriesDeleted_RemovesEveryLinkedOccurrenceOnce(SeriesShape shape, bool masterFirst, bool masterAloneRemoved)
    {
        // Arrange
        using var world = await SeriesWorldAsync(shape, masterFirst);
        var series = world.Graph.AddSeries("Fabrikam weekly", FirstStart, TimeSpan.FromHours(1), count: 30);
        var single = world.Graph.Add("Contoso review", TriggerWorld.Today.AddDays(4).AddHours(14), TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var linked = await world.ActiveLinkKeysAsync(series);
        world.Graph.SeriesDeletionRemovesMasterOnly = masterAloneRemoved;
        world.Graph.Delete(series);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.NotEmpty(linked);
        Assert.Equal(linked.Order(StringComparer.Ordinal), requests.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(requests, request => Assert.True(request.IsRemoval()));
        Assert.Equal([single], await world.ActiveLinkKeysAsync());
    }

    [Theory]
    [MemberData(nameof(ShapesAndOrders))]
    public async Task Read_SingleEventMadeRecurring_RemovesItsOldMirrorAndCreatesTheOccurrencesWithoutTheMaster(SeriesShape shape, bool masterFirst)
    {
        // Arrange
        // Outlook keeps the event's id, which is now the series master's: the master must not reach the action, and
        // the mirror of the former single event must not stay beside the new occurrences.
        using var world = await SeriesWorldAsync(shape, masterFirst);
        var id = world.Graph.Add("Fabrikam check-in", TriggerWorld.Today.AddDays(4).AddHours(9), TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.MakeRecurring(id, count: 4);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var occurrences = world.Graph.OccurrenceIds(id, WindowStart, WindowEnd);
        Assert.Equal(4, occurrences.Count);
        Assert.True(Assert.Single(requests, request => request.SourceKey == id).IsRemoval());
        Assert.Equal(occurrences.Order(StringComparer.Ordinal), requests.Where(request => request.IsCreation()).Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.Equal(occurrences.Order(StringComparer.Ordinal), (await world.ActiveLinkKeysAsync()).Order(StringComparer.Ordinal));
    }

    private static DateTime Start(int occurrence) => FirstStart.AddDays(7 * occurrence);

    private static async Task<TriggerWorld> SeriesWorldAsync(SeriesShape shape, bool masterFirst)
    {
        var world = await TriggerWorld.StartAsync();
        world.Graph.SeriesShape = shape;
        world.Graph.SeriesMasterFirst = masterFirst;
        return world;
    }
}
