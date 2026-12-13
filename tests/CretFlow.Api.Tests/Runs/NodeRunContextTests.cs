using CretFlow.Api.Runs;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Runs;

// The throttle budget of a run: 5 minutes of waiting in all (REQ-045).
public sealed class NodeRunContextTests
{
    [Fact]
    public async Task WaitForThrottle_WaitsWithinTheBudget_AnswersTrueAfterTheWaitAndFalseOnceTheBudgetCannotCoverAWait()
    {
        // Arrange
        var clock = new FakeTimeProvider(RunWorld.Start);
        using var stopping = new CancellationTokenSource();
        var context = Context(clock, stopping.Token);

        // Act
        var first = context.WaitForThrottleAsync(TimeSpan.FromMinutes(4), TestContext.Current.CancellationToken);
        var pendingBeforeTheWait = !first.IsCompleted;
        clock.Advance(TimeSpan.FromMinutes(4));
        var afterTheWait = await first;
        var beyondTheBudget = await context.WaitForThrottleAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(pendingBeforeTheWait);
        Assert.True(afterTheWait);
        Assert.False(beyondTheBudget);
        Assert.Equal(TimeSpan.FromMinutes(1), context.ThrottleBudgetLeft);
    }

    [Fact]
    public async Task WaitForThrottle_ApplicationStopsDuringTheWait_AnswersFalseAtOnce()
    {
        // Arrange
        var clock = new FakeTimeProvider(RunWorld.Start);
        using var stopping = new CancellationTokenSource();
        var context = Context(clock, stopping.Token);
        var waiting = context.WaitForThrottleAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        // Act
        await stopping.CancelAsync();

        // Assert
        Assert.False(await waiting);
    }

    private static NodeRunContext Context(TimeProvider clock, CancellationToken stopping) =>
        new(Guid.NewGuid(), new NoTokens(), clock, null!, new RunProgress(), stopping);

    private sealed class NoTokens : IAccessTokenSource
    {
        public Task<AccessTokenResult> GetAccessTokenAsync(Guid connectionId, CancellationToken cancellationToken) => throw new InvalidOperationException("No test asks for a token.");

        public Task<AccessTokenResult> GetFreshAccessTokenAsync(Guid connectionId, string refusedAccessToken, CancellationToken cancellationToken) => throw new InvalidOperationException("No test asks for a token.");
    }
}
