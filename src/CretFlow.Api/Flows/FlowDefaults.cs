using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows;

// The settings a new flow starts from (REQ-015), one row. Changing those changes no existing flow: each flow keeps
// its own in its definition. TitleRetentionDays is the exception: it is global, not copied into a flow, and applies to
// the run items of every flow at once (REQ-059, S-028). The ranges are the node types' own; runs are kept for a fixed
// 180 days.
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

    // Settings the template checked, and a title retention within its range. No existing flow changes with it.
    public void Change(FlowDefaultsChange change)
    {
        if (change.TitleRetentionDays is < TitleRetentionMinimumDays or > TitleRetentionMaximumDays)
        {
            throw new ArgumentOutOfRangeException(nameof(change), $"The title retention is {TitleRetentionMinimumDays} to {TitleRetentionMaximumDays} days.");
        }

        DaysBack = change.Window.DaysBack;
        DaysAhead = change.Window.DaysAhead;
        IntervalMinutes = change.Window.IntervalMinutes;
        DetailLevel = change.Shape.DetailLevel;
        UnansweredMark = change.Shape.UnansweredMark;
        TentativeMark = change.Shape.TentativeMark;
        DeclinedMark = change.Shape.DeclinedMark;
        MirrorDeclined = change.Shape.MirrorDeclined;
        PrivateAppointments = change.Shape.PrivateAppointments;
        Reminders = change.Reminders;
        MarkerEnabled = change.MarkerEnabled;
        MarkerDelayMinutes = change.MarkerDelayMinutes;
        GuardMinimum = change.Flow.GuardMinimum;
        GuardPercent = change.Flow.GuardPercent;
        TitleRetentionDays = change.TitleRetentionDays;
    }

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
