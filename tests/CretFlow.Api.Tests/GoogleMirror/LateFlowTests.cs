using CretFlow.Api.Attention;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;

namespace CretFlow.Api.Tests.GoogleMirror;

// A flow whose runs keep failing (S-039): late in the flows list after three intervals, counted from its last
// successful run or, when later, from its enabling (REQ-047); the flow.late attention item an hour after that (REQ-048);
// and the stop marker after the marker delay (REQ-078). The flows of these tests have an interval of 2 minutes.
public sealed class LateFlowTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    // Added 2026-12-13: an enabled flow that never had a successful run.
    [Fact]
    public async Task Check_EnabledFlowWhoseRunsAllFail_IsLateGetsTheItemAndTheMarker()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);

        // Act: runs that fail, each followed by the minute's check; late from 6 minutes after the enabling.
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(5));
        var notYetLate = await LateAsync(browser);
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(2));
        var late = await LateAsync(browser);
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(28));
        var itemsBeforeAnHour = await world.AttentionAsync(AttentionKinds.FlowLate);
        var markersBeforeTheDelay = world.VisibleMarkers().Count;
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(2));
        var markers = world.VisibleMarkers();
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(30));

        // Assert
        Assert.False(notYetLate);
        Assert.True(late);
        Assert.Empty(itemsBeforeAnHour);
        Assert.Equal(0, markersBeforeTheDelay);
        Assert.Contains("No run of the flow has succeeded", Assert.Single(markers).Description, StringComparison.Ordinal);
        var item = Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate));
        Assert.True(item.IsOpen);
        Assert.Null(item.Details.Action);
        Assert.DoesNotContain(await world.World.RunsAsync(world.FlowId), run => run.Outcome == RunOutcome.Succeeded);
    }

    // REQ-047, second scenario, "until REQ-048 applies"; REQ-048 for the kind "late for an hour".
    [Fact]
    public async Task Check_ActiveFlowWithoutASuccessForThreeIntervalsAndAnHour_OneItemThatClosesAfterTheNextSuccessfulRun()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        await FailingRunAfterAsync(world, (3 * Interval) + TimeSpan.FromMinutes(59));
        Assert.Empty(await world.AttentionAsync(AttentionKinds.FlowLate));

        // Act
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(2));
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(2));
        var whileLate = await world.AttentionAsync(AttentionKinds.FlowLate);
        world.World.Clock.Advance(TimeSpan.FromMinutes(1));
        await world.RunExpectingAsync();
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        var open = Assert.Single(whileLate);
        Assert.True(open.IsOpen);
        Assert.True(open.LastSeenAt > open.FirstSeenAt);
        var closed = Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate));
        Assert.Equal(open.Id, closed.Id);
        Assert.False(closed.IsOpen);
        Assert.Empty(world.VisibleMarkers());
    }

    // A flow the owner enables again after a while is not late at once, though its last success is old.
    [Fact]
    public async Task FlowsList_FlowEnabledAgainAfterADay_IsNotLateUntilThreeIntervalsHavePassed()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        await world.ChangeFlowAsync(flow => flow.Disable());
        world.World.Clock.Advance(TimeSpan.FromDays(1));
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        await world.ChangeFlowAsync(flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));

        // Act
        var atOnce = await LateAsync(browser);
        world.World.Clock.Advance((3 * Interval) + TimeSpan.FromSeconds(1));
        var later = await LateAsync(browser);

        // Assert
        Assert.False(atOnce);
        Assert.True(later);
    }

    // A flow resumed after a long pause waits for its first run: no late item meanwhile, and its marker stays until a run
    // succeeds, since it has not mirrored all that time.
    [Fact]
    public async Task Check_FlowResumedAfterALongPause_NoLateItemBeforeItsRunAndTheMarkerGoesWithTheSuccessfulRun()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.GoogleQuota);
        await world.CheckAfterAsync(TimeSpan.FromHours(3));
        Assert.Single(world.VisibleMarkers());
        await world.ChangeFlowAsync(flow =>
        {
            flow.Resume();
            flow.MakeDue(world.World.Clock.GetUtcNow().UtcDateTime);
        });

        // Act
        await world.CheckAfterAsync(TimeSpan.FromSeconds(1));
        var markerBeforeTheRun = world.VisibleMarkers().Count;
        var itemsBeforeTheRun = await world.AttentionAsync(AttentionKinds.FlowLate);
        await world.RunExpectingAsync();
        await world.CheckAsync();

        // Assert
        Assert.Equal(1, markerBeforeTheRun);
        Assert.Empty(itemsBeforeTheRun);
        Assert.Empty(world.VisibleMarkers());
        Assert.Empty(await world.AttentionAsync(AttentionKinds.FlowLate));
    }

    // A late flow that stays due and is not run (no scheduler runs it) is what the owner must hear about: the quiet
    // moment before a due run ends once the flow has been due for longer than one interval, and the item is raised.
    [Fact]
    public async Task Check_LateFlowDueForLongerThanAnIntervalWithoutARun_GetsTheItem()
    {
        // Arrange: a success, then nothing runs; its next due time passes and stays passed.
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        var dueAt = (await world.World.FlowAsync(world.FlowId)).NextDueAt!.Value;
        world.World.Clock.Advance((3 * Interval) + TimeSpan.FromMinutes(61));
        Assert.True(world.World.Clock.GetUtcNow().UtcDateTime - dueAt > Interval);

        // Act
        await world.CheckAsync();

        // Assert
        Assert.True(Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate)).IsOpen);
    }

    // A flow resumed after a long pause and then not run: no item in the moment before its run, the item once it has been
    // due for longer than one interval.
    [Fact]
    public async Task Check_FlowResumedAfterALongPauseAndNotRun_GetsTheItemOnceDueForLongerThanAnInterval()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.GoogleQuota);
        await world.CheckAfterAsync(TimeSpan.FromHours(3));
        await world.ChangeFlowAsync(flow =>
        {
            flow.Resume();
            flow.MakeDue(world.World.Clock.GetUtcNow().UtcDateTime);
        });

        // Act
        await world.CheckAfterAsync(Interval - TimeSpan.FromSeconds(1));
        var withinAnInterval = await world.AttentionAsync(AttentionKinds.FlowLate);
        await world.CheckAfterAsync(TimeSpan.FromSeconds(2));

        // Assert
        Assert.Empty(withinAnInterval);
        Assert.True(Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate)).IsOpen);
        Assert.Single(world.VisibleMarkers());
    }

    // A late flow the owner disables is no longer late: its item closes and its marker goes.
    [Fact]
    public async Task Check_LateFlowDisabled_ItemClosesAndMarkerGoes()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await FailingRunAfterAsync(world, TimeSpan.FromMinutes(70));
        Assert.True(Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate)).IsOpen);
        Assert.Single(world.VisibleMarkers());
        await world.ChangeFlowAsync(flow => flow.Disable());

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.False(Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate)).IsOpen);
        Assert.Empty(world.VisibleMarkers());
    }

    // The clock moves on, a run fails reading Graph, and the minute's check follows, as when the scheduler runs the flow.
    private static async Task FailingRunAfterAsync(MirrorWorld world, TimeSpan wait)
    {
        world.World.Clock.Advance(wait);
        world.Graph.FailNext(GraphFault.Unreadable, GraphCall.Delta);
        await world.RunExpectingAsync(RunOutcome.Failed);
        await world.CheckAsync();
    }

    private static async Task<bool> LateAsync(Browser browser) =>
        Assert.Single(await FlowManagementSeed.FlowsAsync(browser)).GetProperty("late").GetBoolean();
}
