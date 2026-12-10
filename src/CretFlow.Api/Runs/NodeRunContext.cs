using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// What the nodes of one run may use. The throttle budget is 5 minutes of waiting per run (REQ-045); a wait it cannot
// cover answers false at once, and so does a wait the stopping application cuts short, so that a node stops with
// ThrottleBudgetSpent instead of holding the shutdown.
internal sealed class NodeRunContext(
    Guid flowId,
    IAccessTokenSource tokens,
    TimeProvider time,
    ILinkRepository links,
    RunProgress progress,
    CancellationToken stopping) : INodeRunContext
{
    public static readonly TimeSpan ThrottleBudget = TimeSpan.FromMinutes(5);

    private readonly ILinkRepository _links = links;
    private readonly RunProgress _progress = progress;
    private readonly CancellationToken _stopping = stopping;
    private readonly Lock _budgetGate = new();
    private TimeSpan _budgetLeft = ThrottleBudget;

    public Guid FlowId { get; } = flowId;

    public IAccessTokenSource Tokens { get; } = tokens;

    public TimeProvider Time { get; } = time;

    public TimeSpan ThrottleBudgetLeft
    {
        get
        {
            lock (_budgetGate)
            {
                return _budgetLeft;
            }
        }
    }

    public async Task<bool> WaitForThrottleAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        if (wait < TimeSpan.Zero)
        {
            wait = TimeSpan.Zero;
        }

        lock (_budgetGate)
        {
            if (wait > _budgetLeft || _stopping.IsCancellationRequested)
            {
                return false;
            }

            _budgetLeft -= wait;
        }

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping);
        try
        {
            await Task.Delay(wait, Time, waiting.Token);
            return true;
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public Task<bool> HasActiveLinkAsync(string sourceKey, CancellationToken cancellationToken) =>
        _links.HasActiveLinkAsync(FlowId, sourceKey, cancellationToken);

    public Task<IReadOnlyList<string>> ActiveSourceKeysOfSeriesAsync(string seriesId, CancellationToken cancellationToken) =>
        _links.ActiveSourceKeysOfSeriesAsync(FlowId, seriesId, cancellationToken);

    public void ReportRead(int count) => _progress.AddRead(FlowId, count);
}
