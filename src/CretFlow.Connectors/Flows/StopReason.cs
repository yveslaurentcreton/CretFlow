namespace CretFlow.Connectors.Flows;

// Why a node ended the run before its batch was done; the executor pauses the flow for each but ThrottleBudgetSpent.
public enum StopReason
{
    SourceReauthorization,
    TargetReauthorization,
    GoogleQuota,
    TargetCalendarMissing,
    ThrottleBudgetSpent,
}
