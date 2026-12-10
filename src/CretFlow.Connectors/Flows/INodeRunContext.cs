using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Flows;

// What a node may use during one run of one flow. The run executor implements it.
public interface INodeRunContext
{
    Guid FlowId { get; }

    IAccessTokenSource Tokens { get; }

    TimeProvider Time { get; }

    // Waits the given time against the run's throttle budget of 5 minutes (REQ-045). False, without waiting, when the
    // wait would spend more than the budget has left: the node then stops with StopReason.ThrottleBudgetSpent.
    Task<bool> WaitForThrottleAsync(TimeSpan wait, CancellationToken cancellationToken);

    // Whether the flow has an active link for the source key, for the trigger's removal confirmation.
    Task<bool> HasActiveLinkAsync(string sourceKey, CancellationToken cancellationToken);

    // The source keys of the flow's active links whose series id is the given one.
    Task<IReadOnlyList<string>> ActiveSourceKeysOfSeriesAsync(string seriesId, CancellationToken cancellationToken);

    // Adds source items the trigger has read, such as one page, to the run's progress.
    void ReportRead(int count);
}
