using System.Text.Json;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows.Shape;

// The processor of the calendar mirror: filters a source event and maps it to its mirror (REQ-029 to REQ-035). Its
// run behaviour (IProcessorNode) is added to this class by S-023.
internal sealed class CalendarShapeNodeType : INodeType
{
    public const string TypeKey = "calendar.shape";

    public const int MarkMaximumLength = 8;

    private static readonly NodeSettingsDeclaration Declaration = new("Decides what each mirror shows: the detail level, the marks for response states, declined meetings and private appointments.",
    [
        new ChoiceSetting(CalendarShapeSettings.DetailLevelName, "Detail level", CalendarShapeSettings.TitleTimeLocation, [CalendarShapeSettings.BusyOnly, CalendarShapeSettings.TitleTimeLocation, CalendarShapeSettings.Full]),
        new GroupSetting(CalendarShapeSettings.MarksName, "Marks at the start of the title",
        [
            new TextSetting(CalendarShapeSettings.UnansweredName, "Unanswered invitation", "[?]", MarkMaximumLength, SingleLine: true),
            new TextSetting(CalendarShapeSettings.TentativeName, "Tentatively accepted", "[~]", MarkMaximumLength, SingleLine: true),
            new TextSetting(CalendarShapeSettings.DeclinedName, "Declined", "[x]", MarkMaximumLength, SingleLine: true),
        ]),
        new BooleanSetting(CalendarShapeSettings.MirrorDeclinedName, "Mirror declined meetings", Default: false),
        new ChoiceSetting(CalendarShapeSettings.PrivateAppointmentsName, "Private appointments", CalendarShapeSettings.Mask, [CalendarShapeSettings.Mask, CalendarShapeSettings.Skip]),
    ]);

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Processor;

    public string? ConnectionProvider => null;

    public JsonElement SettingsSchema => Declaration.Schema;

    public JsonElement DefaultSettings => Declaration.Defaults;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => Declaration.Validate(settings);
}

// The settings of a node that passed validation. The marks are the texts without the space the title adds after them.
internal sealed record CalendarShapeSettings(DetailLevel DetailLevel, string UnansweredMark, string TentativeMark, string DeclinedMark, bool MirrorDeclined, PrivateAppointments PrivateAppointments)
{
    public const string DetailLevelName = "detailLevel";
    public const string MarksName = "marks";
    public const string UnansweredName = "unanswered";
    public const string TentativeName = "tentative";
    public const string DeclinedName = "declined";
    public const string MirrorDeclinedName = "mirrorDeclined";
    public const string PrivateAppointmentsName = "privateAppointments";
    public const string BusyOnly = "busyOnly";
    public const string TitleTimeLocation = "titleTimeLocation";
    public const string Full = "full";
    public const string Mask = "mask";
    public const string Skip = "skip";

    public static CalendarShapeSettings Read(JsonElement settings)
    {
        var marks = settings.GetProperty(MarksName);
        return new(
            settings.GetProperty(DetailLevelName).GetString() switch
            {
                BusyOnly => DetailLevel.BusyOnly,
                Full => DetailLevel.Full,
                _ => DetailLevel.TitleTimeLocation,
            },
            marks.GetProperty(UnansweredName).GetString()!,
            marks.GetProperty(TentativeName).GetString()!,
            marks.GetProperty(DeclinedName).GetString()!,
            settings.GetProperty(MirrorDeclinedName).GetBoolean(),
            settings.GetProperty(PrivateAppointmentsName).GetString() == Skip ? PrivateAppointments.Skip : PrivateAppointments.Mask);
    }
}

internal enum DetailLevel
{
    BusyOnly,
    TitleTimeLocation,
    Full,
}

internal enum PrivateAppointments
{
    Mask,
    Skip,
}
