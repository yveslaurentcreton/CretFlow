namespace CretFlow.Api.Runs;

// What ExecuteRun.ExecuteAsync did: started no run, finished one with its outcome, or ended one before its end because
// the lease was lost or the application is stopping (the run is then stored as far as it got, without an outcome).
internal abstract record RunExecution
{
    private RunExecution()
    {
    }

    public sealed record NotStarted(RunNotStartedReason Reason) : RunExecution;

    public sealed record Finished(Guid RunId, RunOutcome Outcome) : RunExecution;

    public sealed record Interrupted(Guid RunId) : RunExecution;
}

internal enum RunNotStartedReason
{
    // This instance does not hold the instance lease (REQ-044).
    NoLease,

    // A run of the flow is active already.
    AlreadyRunning,

    FlowNotFound,

    // Only an active flow runs: not a disabled, paused or deleting one.
    FlowNotActive,
}
