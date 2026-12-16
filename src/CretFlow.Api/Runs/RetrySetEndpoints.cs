using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Runs;

// Resumes a flow that a run paused for Google's usage limit, for its missing target calendar or for a definition that
// cannot run (REQ-017, REQ-045, S-046): the flow is active again and due now, and its pause's item is resolved in the
// same save. A run that finds the cause still there reopens that same item. A flow that still has such an item open,
// such as one the owner disabled while it was paused for it, is answered too (wave 6, S-054: an open item of a flow can
// always be answered): the item is resolved, a disabled flow stays disabled, a flow paused for another reason stays
// paused, and an active one is due now. Any other flow answers notPaused, since its pause has a way out of its own (a
// re-authorization, the removals' confirmation), it is being deleted, or nothing waits. A save that loses to another
// writer of the flow is tried once more on fresh data.
internal sealed partial class ResumeFlow(
    IFlowRepository flows,
    FlowFailureAttention attention,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ResumeFlow> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowFailureAttention _attention = attention;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ResumeFlow> _logger = logger;

    public Task<RetrySetOutcome> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        RetrySetChange.TwiceAsync(_unitOfWork, () => ResumeAsync(id, cancellationToken));

    private async Task<RetrySetOutcome> ResumeAsync(Guid id, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new RetrySetOutcome.NotFound();
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (flow is { State: FlowState.Paused, PauseReason: PauseReason.GoogleQuota or PauseReason.TargetCalendarMissing or PauseReason.DefinitionNotRunnable })
        {
            flow.Resume();
            flow.MakeDue(now);
        }
        else if (flow.State is not FlowState.Deleting && await _attention.AwaitsResumeAsync(flow.Id, cancellationToken))
        {
            if (flow.State is FlowState.Active)
            {
                flow.MakeDue(now);
            }
        }
        else
        {
            _unitOfWork.DiscardChanges();
            return new RetrySetOutcome.NotPaused(flow.State, flow.PauseReason);
        }

        await _attention.ResumedAsync(flow.Id, now, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogResumed(_logger, id);
        return new RetrySetOutcome.Changed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} resumed by the owner")]
    private static partial void LogResumed(ILogger logger, Guid flowId);
}

// Tries every abandoned item of a flow again (REQ-042): each from attempt 0 and due now, the flow's item for them
// resolved, and an active flow due now, all in one save. A flow being deleted answers flowDeleting.
//
// A run may abandon another item at the same moment (S-055). The flow's item is read before the abandoned items: an
// abandonment saved after that read changes the item, so this save loses on the item's version and the answer is made
// once more on what is stored then, which resets that item too. No item is left abandoned behind a resolved item. And
// when no item was open at that read while items are abandoned after it, a run opened the item for them in between: it
// is resolved with them, so no open item is left that lists nothing.
internal sealed partial class RetryAbandonedItems(
    IFlowRepository flows,
    IRetryItemRepository retryItems,
    FlowFailureAttention attention,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<RetryAbandonedItems> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly IRetryItemRepository _retryItems = retryItems;
    private readonly FlowFailureAttention _attention = attention;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RetryAbandonedItems> _logger = logger;

    public Task<RetrySetOutcome> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        RetrySetChange.TwiceAsync(_unitOfWork, () => RetryAsync(id, cancellationToken));

    private async Task<RetrySetOutcome> RetryAsync(Guid id, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new RetrySetOutcome.NotFound();
        }

        // A flow being deleted removes its mirrors and then itself: nothing is tried again for it.
        if (flow.State is FlowState.Deleting)
        {
            _unitOfWork.DiscardChanges();
            return new RetrySetOutcome.FlowDeleting(flow.State);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var resolved = await _attention.RetriedAsync(id, now, cancellationToken);
        var abandoned = await _retryItems.ListAbandonedAsync(id, cancellationToken);
        if (!resolved && abandoned.Count > 0)
        {
            await _attention.RetriedAsync(id, now, cancellationToken);
        }

        foreach (var item in abandoned)
        {
            item.Reset(now);
        }

        if (flow.State is FlowState.Active)
        {
            flow.MakeDue(now);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogRetried(_logger, id, abandoned.Count);
        return new RetrySetOutcome.Changed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId}: {Count} abandoned items are tried again at the owner's request")]
    private static partial void LogRetried(ILogger logger, Guid flowId, int count);
}

internal abstract record RetrySetOutcome
{
    private RetrySetOutcome()
    {
    }

    public sealed record Changed : RetrySetOutcome;

    public sealed record NotFound : RetrySetOutcome;

    public sealed record NotPaused(FlowState State, PauseReason? PauseReason) : RetrySetOutcome;

    public sealed record FlowDeleting(FlowState State) : RetrySetOutcome;

    // Another writer saved the flow twice while it was changed.
    public sealed record Conflict : RetrySetOutcome;
}

internal static class RetrySetChange
{
    // A change that lost its save to another writer is made once more on fresh data; a second loss is a conflict.
    public static async Task<RetrySetOutcome> TwiceAsync(IUnitOfWork unitOfWork, Func<Task<RetrySetOutcome>> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await change();
            }
            catch (ConcurrentUpdateException) when (attempt < 2)
            {
                unitOfWork.DiscardChanges();
            }
            catch (ConcurrentUpdateException)
            {
                unitOfWork.DiscardChanges();
                return new RetrySetOutcome.Conflict();
            }
        }
    }
}

// POST /api/flows/{id}/resume and POST /api/flows/{id}/retry-items/retry, on the flows group (the instance lease's
// gate answers 503 without the lease).
internal static class RetrySetEndpoints
{
    public const string NotPaused = "notPaused";

    public const string FlowDeleting = "flowDeleting";

    public static IServiceCollection AddRetrySet(this IServiceCollection services)
    {
        services.AddScoped<FlowFailureAttention>();
        services.AddScoped<ResumeFlow>();
        services.AddScoped<RetryAbandonedItems>();
        services.AddScoped<Attention.IAttentionSubjects, FlowAttentionSubjects>();
        return services;
    }

    public static RouteGroupBuilder MapRetrySet(this RouteGroupBuilder flows)
    {
        flows.MapPost("/{id:guid}/resume", ResumeAsync);
        flows.MapPost("/{id:guid}/retry-items/retry", RetryAsync);
        return flows;
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> ResumeAsync(Guid id, ResumeFlow resumeFlow, CancellationToken cancellationToken) =>
        Answer(await resumeFlow.ExecuteAsync(id, cancellationToken));

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RetryAsync(Guid id, RetryAbandonedItems retryAbandonedItems, CancellationToken cancellationToken) =>
        Answer(await retryAbandonedItems.ExecuteAsync(id, cancellationToken));

    private static Results<NoContent, NotFound, ProblemHttpResult> Answer(RetrySetOutcome outcome) => outcome switch
    {
        RetrySetOutcome.Changed => TypedResults.NoContent(),
        RetrySetOutcome.NotFound => TypedResults.NotFound(),
        RetrySetOutcome.NotPaused notPaused => TypedResults.Problem(
            title: "Only a flow paused for Google's usage limit, a missing target calendar or a definition that cannot run can be resumed here.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                ["reason"] = NotPaused,
                ["state"] = ConnectionApiValues.Of(notPaused.State),
                ["pauseReason"] = ConnectionApiValues.Of(notPaused.PauseReason),
            }),
        RetrySetOutcome.FlowDeleting deleting => TypedResults.Problem(
            title: "The flow is being deleted.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                ["reason"] = FlowDeleting,
                ["state"] = ConnectionApiValues.Of(deleting.State),
            }),
        RetrySetOutcome.Conflict => TypedResults.Problem(
            title: "The flow changed while this request ran. Reload it and try again.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
        _ => throw new System.Diagnostics.UnreachableException(),
    };
}
