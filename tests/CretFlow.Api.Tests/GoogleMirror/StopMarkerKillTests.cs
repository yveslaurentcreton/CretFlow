using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Runs;

namespace CretFlow.Api.Tests.GoogleMirror;

// A process kill at any point of the stop marker's writes (S-039): the data directory as the kill left it, and a fresh
// application on it with the same Google. Whatever the point, the next check leaves exactly one marker while the flow
// is stopped, and none once it mirrors again: never two, and never one that stays for ever.
public sealed class StopMarkerKillTests
{
    // Where the kill happens: the hook, which of its passes, and what came before.
    public static TheoryData<string, string, int> KillPoints => new()
    {
        // The id is saved; the insert is not sent.
        { "first marker", nameof(RunHook.MarkerIntended), 1 },

        // Google inserted the marker; its day is not saved.
        { "first marker", nameof(RunHook.AfterMarkerWrite), 1 },

        // Google moved the marker to the next day; the flow still has the day before.
        { "next day", nameof(RunHook.AfterMarkerWrite), 2 },

        // The owner deleted the marker by hand: the next generation's id is saved, not sent.
        { "deleted by hand", nameof(RunHook.MarkerIntended), 2 },

        // The owner deleted the marker by hand: Google inserted the next generation; the flow does not know it is shown.
        { "deleted by hand", nameof(RunHook.AfterMarkerWrite), 2 },

        // Google inserted the marker, and the flow mirrors again before the next check: only the id saved before the
        // insert tells the check that there is a marker to remove.
        { "first marker, then mirrors", nameof(RunHook.AfterMarkerWrite), 1 },

        // The flow mirrors again: Google deleted the marker; the flow still holds its id.
        { "removal", nameof(RunHook.AfterMarkerWrite), 2 },
    };

    [Theory]
    [MemberData(nameof(KillPoints))]
    public async Task Check_KilledDuringAMarkerWrite_NextCheckLeavesOneMarkerAndNoneOnceTheFlowMirrors(string scenario, string hook, int occurrence)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        var kill = ProcessKill.At(world.World, Enum.Parse<RunHook>(hook), occurrence);
        world.World.Clock.Advance(TimeSpan.FromMinutes(31));
        if (!scenario.StartsWith("first marker", StringComparison.Ordinal))
        {
            await world.CheckAsync();
            Assert.Single(world.VisibleMarkers());
        }

        switch (scenario)
        {
            case "next day":
                world.World.Clock.Advance(TimeSpan.FromDays(1));
                break;
            case "deleted by hand":
                world.Google.DeleteByHand(Assert.Single(world.VisibleMarkers()).Id);
                break;
            case "removal":
                await ResumeAndRunAsync(world);
                break;
        }

        // Act
        await world.CheckAsync();
        Assert.NotNull(kill.Copy);
        world.World.RestartOn(kill.Copy);
        if (scenario == "first marker, then mirrors")
        {
            await ResumeAndRunAsync(world);
        }

        await world.CheckAsync();
        var whileStopped = world.VisibleMarkers();
        if (scenario is not ("removal" or "first marker, then mirrors"))
        {
            await ResumeAndRunAsync(world);
        }

        await world.CheckAsync();

        // Assert
        if (scenario is "removal" or "first marker, then mirrors")
        {
            Assert.Empty(whileStopped);
        }
        else
        {
            var marker = Assert.Single(whileStopped);
            Assert.Equal(DateOnly.FromDateTime(world.World.Clock.GetUtcNow().UtcDateTime), marker.Start!.Date);
        }

        Assert.Empty(world.VisibleMarkers());
        Assert.Null((await world.World.FlowAsync(world.FlowId)).MarkerEventId);
    }

    private static async Task ResumeAndRunAsync(MirrorWorld world)
    {
        await world.ChangeFlowAsync(flow =>
        {
            flow.Resume();
            flow.MakeDue(world.World.Clock.GetUtcNow().UtcDateTime);
        });
        await world.RunExpectingAsync();
    }
}
