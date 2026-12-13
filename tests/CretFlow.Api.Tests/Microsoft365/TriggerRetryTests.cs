using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Microsoft365;

// The retry set over the Microsoft 365 trigger's single read: an item the trigger could not read is read again later by
// id, and an event gone by then is a removal (REQ-024, REQ-042).
public sealed class TriggerRetryTests
{
    private static readonly DateTime NextWeek = TriggerWorld.Today.AddDays(4).AddHours(9);

    // REQ-024, second scenario, the "retried later" half.
    [Fact]
    public async Task Retry_ConfirmationThatAnswered503_IsReadAgainLaterAndRemovesTheMirror()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var id = world.Graph.Add("Contoso steering group", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Delete(id);
        world.Graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Event, times: TriggerWorld.HandlerAttempts);
        await world.RunExpectingAsync(RunOutcome.FailedItems);
        await world.AdvanceAsync(TimeSpan.FromMinutes(1));

        // Act
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.Single(graphRequests, request => request.Call == GraphCall.Event && request.Address.AbsolutePath.EndsWith(id, StringComparison.Ordinal));
        var request = Assert.Single(requests);
        Assert.Equal(id, request.SourceKey);
        Assert.True(request.IsRemoval());
        Assert.Empty(await world.ActiveLinkKeysAsync());
        Assert.Empty(await world.World.RetryItemsAsync(world.FlowId));
    }

    // An item unreadable through a 404 on its details read (graph.404) whose event is gone when it is read again: the
    // linked one's mirror is removed, the unlinked one only leaves the retry set.
    [Fact]
    public async Task Retry_ItemsUnreadableThroughGraph404WhoseEventsAreGone_RemovesTheLinkedMirrorAndDropsTheUnlinkedItem()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.ListsSinglesWithoutDetails = true;
        var linked = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Rename(linked, "Contoso review, moved");
        world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));
        world.Graph.FailNext(GraphFault.NotFound, GraphCall.Event, times: 2);
        await world.RunExpectingAsync(RunOutcome.FailedItems);
        Assert.Equal(2, (await world.World.RetryItemsAsync(world.FlowId)).Count);
        await world.AdvanceAsync(TimeSpan.FromMinutes(1));
        world.Graph.FailNext(GraphFault.NotFound, GraphCall.Event, times: 2);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var request = Assert.Single(requests);
        Assert.Equal(linked, request.SourceKey);
        Assert.True(request.IsRemoval());
        Assert.Empty(await world.ActiveLinkKeysAsync());
        Assert.Empty(await world.World.RetryItemsAsync(world.FlowId));
    }
}
