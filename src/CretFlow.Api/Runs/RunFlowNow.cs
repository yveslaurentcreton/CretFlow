using CretFlow.Api.Flows;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Runs;

// "Run now" (REQ-017): starts a run of an active flow at once, in a run slot like a scheduled run, recorded with the
// reason runNow. The run goes on in the background on the application's stopping token; the answer carries its start.
// A flow with a run under way gets no second run, and a disabled, paused or deleting flow none at all.
internal sealed class RunFlowNow(IFlowRepository flows, RunSlots slots)
{
    private readonly IFlowRepository _flows = flows;
    private readonly RunSlots _slots = slots;

    public async Task<RunFlowNowOutcome> ExecuteAsync(Guid flowId, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(flowId, cancellationToken);
        if (flow is null)
        {
            return new RunFlowNowOutcome.NotFound();
        }

        if (flow.State is not FlowState.Active)
        {
            return new RunFlowNowOutcome.FlowNotActive(flow.State);
        }

        return _slots.TryStart(flowId, RunReason.RunNow) switch
        {
            RunSlotStart.Started started => new RunFlowNowOutcome.Started(started.StartedAt),
            RunSlotStart.FlowBusy => new RunFlowNowOutcome.RunInProgress(),
            RunSlotStart.NoFreeSlot => new RunFlowNowOutcome.NoFreeSlot(),
            _ => new RunFlowNowOutcome.Stopping(),
        };
    }
}

internal abstract record RunFlowNowOutcome
{
    private RunFlowNowOutcome()
    {
    }

    public sealed record Started(DateTime StartedAt) : RunFlowNowOutcome;

    public sealed record NotFound : RunFlowNowOutcome;

    public sealed record FlowNotActive(FlowState State) : RunFlowNowOutcome;

    public sealed record RunInProgress : RunFlowNowOutcome;

    public sealed record NoFreeSlot : RunFlowNowOutcome;

    public sealed record Stopping : RunFlowNowOutcome;
}

internal sealed record RunFlowNowResponse(DateTime StartedAt);

// POST /api/flows/{id}/run, on the flows group (the instance lease's gate answers 503 without the lease).
internal static class RunNowEndpoint
{
    public const string RunInProgress = "runInProgress";
    public const string FlowNotActive = "flowNotActive";
    public const string NoFreeSlot = "noFreeSlot";

    public static RouteGroupBuilder MapRunNow(this RouteGroupBuilder flows)
    {
        flows.MapPost("/{id:guid}/run", RunNowAsync);
        return flows;
    }

    private static async Task<Results<Accepted<RunFlowNowResponse>, NotFound, ProblemHttpResult>> RunNowAsync(Guid id, RunFlowNow runFlowNow, CancellationToken cancellationToken) =>
        await runFlowNow.ExecuteAsync(id, cancellationToken) switch
        {
            RunFlowNowOutcome.Started started => TypedResults.Accepted((string?)null, new RunFlowNowResponse(started.StartedAt)),
            RunFlowNowOutcome.NotFound => TypedResults.NotFound(),
            RunFlowNowOutcome.FlowNotActive notActive => TypedResults.Problem(
                title: "Only an enabled flow that is not paused can run.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = FlowNotActive, ["state"] = Connections.ConnectionApiValues.Of(notActive.State) }),
            RunFlowNowOutcome.RunInProgress => TypedResults.Problem(
                title: "A run of this flow is in progress.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = RunInProgress }),
            RunFlowNowOutcome.NoFreeSlot => TypedResults.Problem(
                title: "Four flows are running. Try again when one of them has finished.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = NoFreeSlot }),
            _ => Connections.InstanceLeaseGate.Refusal(),
        };
}
