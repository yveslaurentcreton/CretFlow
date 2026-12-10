using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows;

// The settings a new flow starts from (REQ-015), one row. Changing them changes no existing flow. The ranges are the
// node types' own; runs are kept for a fixed 180 days, and titles in run items for TitleRetentionDays (REQ-059).
internal sealed class FlowDefaults
{
    public const int SingletonId = 1;
    public const int RunRetentionDays = 180;
    public const int TitleRetentionMinimumDays = 0;
    public const int TitleRetentionMaximumDays = 365;

    private FlowDefaults()
    {
    }

    public int Id { get; private set; }

    public int DaysBack { get; private set; }

    public int DaysAhead { get; private set; }

    public int IntervalMinutes { get; private set; }

    public DetailLevel DetailLevel { get; private set; }

    public string UnansweredMark { get; private set; } = "";

    public string TentativeMark { get; private set; } = "";

    public string DeclinedMark { get; private set; } = "";

    public bool MirrorDeclined { get; private set; }

    public PrivateAppointments PrivateAppointments { get; private set; }

    public ReminderMode Reminders { get; private set; }

    public int GuardMinimum { get; private set; }

    public int GuardPercent { get; private set; }

    public bool MarkerEnabled { get; private set; }

    public int MarkerDelayMinutes { get; private set; }

    public int TitleRetentionDays { get; private set; }

    // The row the FlowKernel migration seeds: the defaults of REQ-015, REQ-028, REQ-059 and REQ-078.
    public static FlowDefaults Initial() => new()
    {
        Id = SingletonId,
        DaysBack = 7,
        DaysAhead = 120,
        IntervalMinutes = 2,
        DetailLevel = DetailLevel.TitleTimeLocation,
        UnansweredMark = "[?]",
        TentativeMark = "[~]",
        DeclinedMark = "[x]",
        MirrorDeclined = false,
        PrivateAppointments = PrivateAppointments.Mask,
        Reminders = ReminderMode.None,
        GuardMinimum = 20,
        GuardPercent = 25,
        MarkerEnabled = true,
        MarkerDelayMinutes = 30,
        TitleRetentionDays = 30,
    };
}
