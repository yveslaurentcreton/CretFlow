using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Google.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.GoogleMirror;

// What the stop marker's tests share over a mirror world: the check of stopped flows as the minute's service makes it,
// with the clock driven for the write pacer, and what Google and the database then hold.
internal static class MarkerWorld
{
    private static readonly TimeSpan MaximumCheckTime = TimeSpan.FromMinutes(1);

    // The flow's markers on a calendar, as Google holds them: cancelled ones included.
    public static IReadOnlyList<FakeEvent> Markers(this MirrorWorld world, Guid? flowId = null, string calendarId = MirrorWorld.CalendarId) =>
        [.. world.Google.Events(calendarId).Where(calendarEvent =>
            calendarEvent.Tags.ContainsKey(MirrorTags.MarkerKey)
            && calendarEvent.Tags.GetValueOrDefault(MirrorTags.FlowKey) == MirrorTags.FlowValue(flowId ?? world.FlowId))];

    // What the owner sees of them.
    public static IReadOnlyList<FakeEvent> VisibleMarkers(this MirrorWorld world, Guid? flowId = null, string calendarId = MirrorWorld.CalendarId) =>
        [.. world.Markers(flowId, calendarId).Where(marker => !marker.IsCancelled)];

    // One check of every flow, as StopMarkerService makes it each minute, with the lease renewed first as the lease's
    // service would have done while the clock moved.
    public static async Task CheckAsync(this MirrorWorld world)
    {
        var application = world.World.Application;
        await application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
        var checking = Task.Run(async () =>
        {
            await using var scope = application.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CheckStoppedFlows>().ExecuteAsync(TestContext.Current.CancellationToken);
        });
        var started = TimeProvider.System.GetTimestamp();
        while (await Task.WhenAny(checking, Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken)) != checking)
        {
            Assert.True(TimeProvider.System.GetElapsedTime(started) < MaximumCheckTime, "The check of stopped flows did not end.");
            world.PacerTime.AdvanceToNextDue(world.World.Clock);
        }

        await checking;
    }

    // Moves the clock and checks, as the service would after that time.
    public static async Task CheckAfterAsync(this MirrorWorld world, TimeSpan wait)
    {
        world.World.Clock.Advance(wait);
        await world.CheckAsync();
    }

    public static Task PauseAsync(this MirrorWorld world, PauseReason reason, Guid? flowId = null) =>
        world.World.ChangeFlowAsync(flowId ?? world.FlowId, flow => flow.Pause(reason, world.World.Clock.GetUtcNow().UtcDateTime));

    public static async Task<IReadOnlyList<CalendarRequest>> RequestsDuringCheckAsync(this MirrorWorld world)
    {
        var before = world.Google.Requests.Count;
        await world.CheckAsync();
        return [.. world.Google.Requests.Skip(before)];
    }

    public static Task<List<AttentionItem>> AttentionAsync(this MirrorWorld world, string kind, Guid? flowId = null)
    {
        var subject = flowId ?? world.FlowId;
        return world.World.ReadAsync(database => database.AttentionItems.AsNoTracking()
            .Where(item => item.Kind == kind && item.SubjectId == subject)
            .ToListAsync());
    }
}
