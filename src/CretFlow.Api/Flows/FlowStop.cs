using CretFlow.Api.Runs;

namespace CretFlow.Api.Flows;

// When a flow is late and when it has stopped mirroring (S-039): one rule for the flows list's "late" (REQ-047), the
// flow.late attention item (REQ-048) and the stop marker (REQ-078).
//
// Late: an active flow without a successful run for three intervals, counted from the later of its last successful run
// and the moment the owner last enabled it. A flow that never had a successful run since it was enabled is late three
// intervals after its enabling, and a flow enabled again after a while is not late at once. The flow is due at once
// when it is enabled, so its enabling is when its first run starts, within one check of the scheduler. A resume does
// not count as an enabling: a flow that was paused has not mirrored meanwhile, and is late until a run succeeds.
//
// Stopped: a paused flow since it was paused, or a late flow since it became late. Disabled and deleting flows are not
// stopped. Only some stops show a marker: the target cannot be written when its connection needs re-authorization or
// its calendar is gone.
internal static class FlowStop
{
    public const int LateAfterIntervals = 3;

    // How long an active flow is late before it gets its flow.late attention item.
    public static readonly TimeSpan LateItemAfter = TimeSpan.FromHours(1);

    // The moment the flow is late from; null while it cannot be (not active, or neither enabled nor ever successful).
    public static DateTime? LateFrom(Flow flow)
    {
        ArgumentNullException.ThrowIfNull(flow);
        if (flow.State is not FlowState.Active)
        {
            return null;
        }

        var from = (flow.LastSuccessAt, flow.EnabledAt) switch
        {
            ({ } success, { } enabled) => success > enabled ? success : enabled,
            ({ } success, null) => success,
            (null, { } enabled) => enabled,
            _ => (DateTime?)null,
        };
        return from + (LateAfterIntervals * DueTimes.IntervalOf(() => flow.Definition));
    }

    public static bool IsLate(Flow flow, DateTime now) => LateFrom(flow) is { } from && now > from;

    // The flow became due less than one interval ago and its run has not started yet: the scheduler starts it within
    // seconds. A flow that stays due longer than that is not being run, which the owner must hear about.
    public static bool AwaitsItsRun(Flow flow, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(flow);
        return flow.NextDueAt is { } due && due <= now && now - due <= DueTimes.IntervalOf(() => flow.Definition);
    }

    // Since when and why the flow has stopped mirroring; null while it has not.
    public static StoppedFlow? Stopped(Flow flow, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(flow);
        if (flow is { State: FlowState.Paused, PauseReason: { } reason, PausedAt: { } pausedAt })
        {
            return new StoppedFlow(pausedAt, reason);
        }

        return LateFrom(flow) is { } lateFrom && now > lateFrom ? new StoppedFlow(lateFrom, Reason: null) : null;
    }
}

// Reason is the pause reason, or null for a flow whose runs keep failing (late).
internal sealed record StoppedFlow(DateTime Since, PauseReason? Reason)
{
    // A marker is written for the guard's held removals, Google's usage limit, a source that needs re-authorization, a
    // definition that cannot run and runs that keep failing; never when the target itself cannot be written to (REQ-078).
    public bool ShowsMarker => Reason is null or PauseReason.RemovalsHeld or PauseReason.GoogleQuota or PauseReason.SourceReauthorization or PauseReason.DefinitionNotRunnable;
}
