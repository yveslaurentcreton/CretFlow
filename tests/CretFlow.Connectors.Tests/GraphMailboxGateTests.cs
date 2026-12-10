using CretFlow.Connectors.Microsoft365.Graph;

namespace CretFlow.Connectors.Tests;

// One passage per connection at a time (REQ-046); other connections pass at once, and a wait can be cancelled.
public sealed class GraphMailboxGateTests
{
    private static readonly Guid First = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Second = new("00000000-0000-0000-0000-000000000002");

    [Fact]
    public async Task EnterAsync_SameConnectionWhileHeld_WaitsUntilThePassageEnds()
    {
        // Arrange
        var gate = new GraphMailboxGate();
        var held = await gate.EnterAsync(First, TestContext.Current.CancellationToken);

        // Act
        var waiting = gate.EnterAsync(First, TestContext.Current.CancellationToken);
        var waitedWhileHeld = !waiting.IsCompleted;
        held.Dispose();
        using var next = await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(waitedWhileHeld);
    }

    [Fact]
    public async Task EnterAsync_OtherConnectionWhileHeld_PassesAtOnce()
    {
        // Arrange
        var gate = new GraphMailboxGate();
        using var held = await gate.EnterAsync(First, TestContext.Current.CancellationToken);

        // Act
        var other = gate.EnterAsync(Second, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(other.IsCompletedSuccessfully);
        (await other).Dispose();
    }

    [Fact]
    public async Task EnterAsync_WaitCancelled_ThrowsAndLeavesTheGateToTheNextCaller()
    {
        // Arrange
        var gate = new GraphMailboxGate();
        var held = await gate.EnterAsync(First, TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        var cancelled = gate.EnterAsync(First, cancellation.Token);

        // Act
        await cancellation.CancelAsync();
        var exception = await Record.ExceptionAsync(() => cancelled);
        held.Dispose();
        held.Dispose();
        using var next = await gate.EnterAsync(First, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var third = gate.EnterAsync(First, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.False(third.IsCompleted, "A passage disposed twice let two callers in.");
        next.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Dispose();
    }
}
