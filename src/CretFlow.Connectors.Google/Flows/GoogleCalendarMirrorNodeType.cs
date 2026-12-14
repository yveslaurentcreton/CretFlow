using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Events;

namespace CretFlow.Connectors.Google.Flows;

// The action of the calendar mirror: one mirror per source event on one Google calendar. The calendar is copied from
// the connection's target calendar when the flow is created; a later change of the connection's target does not move
// the flow. ApplyAsync applies one shaped item against its link entry as the apply table says (GoogleMirrorApply).
public sealed class GoogleCalendarMirrorNodeType(
    IGoogleCalendarEventsClient events,
    IGoogleCalendarListClient calendars,
    IGoogleCalendarAccessSource calendarAccess,
    GoogleWritePacer pacer) : IActionNode
{
    private readonly IGoogleCalendarEventsClient _events = events;
    private readonly IGoogleCalendarListClient _calendars = calendars;
    private readonly IGoogleCalendarAccessSource _calendarAccess = calendarAccess;
    private readonly GoogleWritePacer _pacer = pacer;

    public const string TypeKey = "google.calendar.mirror";

    // Google's calendar ids and the names CretFlow keeps of them, as the connection stores its target calendar.
    public const int CalendarIdMaximumLength = 1024;
    public const int CalendarNameMaximumLength = 100;

    private static readonly NodeSettingsDeclaration Declaration = new("Writes one event per source event on one Google calendar.",
    [
        new TextSetting(GoogleCalendarMirrorSettings.CalendarIdName, "Calendar id", Default: null, CalendarIdMaximumLength, SingleLine: true),
        new TextSetting(GoogleCalendarMirrorSettings.CalendarNameName, "Calendar name", Default: null, CalendarNameMaximumLength, SingleLine: true),
        new ChoiceSetting(GoogleCalendarMirrorSettings.RemindersName, "Reminders", GoogleCalendarMirrorSettings.RemindersNone, [GoogleCalendarMirrorSettings.RemindersNone, GoogleCalendarMirrorSettings.RemindersCalendarDefault]),
        new BooleanSetting(GoogleCalendarMirrorSettings.MarkerEnabledName, "Marker when the flow stops", Default: true),
        new IntegerSetting(GoogleCalendarMirrorSettings.MarkerDelayMinutesName, "Marker delay in minutes", Default: 30, Minimum: 5, Maximum: 1440),
    ]);

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Action;

    public string? ConnectionProvider => ProviderKeys.Google;

    public JsonElement SettingsSchema => Declaration.Schema;

    // Without calendarId and calendarName, which come from the connection when the flow is created.
    public JsonElement DefaultSettings => Declaration.Defaults;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => Declaration.Validate(settings);

    public Task<ApplyOutcome> ApplyAsync(ApplyRequest request, INodeRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var settings = GoogleCalendarMirrorSettings.Read(request.Settings);
        return new GoogleMirrorApply(_events, _calendars, _calendarAccess, _pacer, context, request, settings).ApplyAsync(cancellationToken);
    }

    // The target check (S-048): the flow's events listed by cf.flow, every page before any change.
    public Task<TargetListing> ListTargetAsync(TargetListRequest request, INodeRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var settings = GoogleCalendarMirrorSettings.Read(request.Settings);
        var apply = new ApplyRequest(request.ConnectionId, request.Settings, request.FlowId, SourceKey: "", Event: null, Link: null);
        return new GoogleMirrorApply(_events, _calendars, _calendarAccess, _pacer, context, apply, settings).ListAsync(request.StartUtc, request.EndUtc, cancellationToken);
    }

    // One correction of the target check, through the rows of the apply table.
    public Task<ApplyOutcome> CheckAsync(CheckRequest request, INodeRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var settings = GoogleCalendarMirrorSettings.Read(request.Settings);
        var apply = new ApplyRequest(request.ConnectionId, request.Settings, request.FlowId, request.SourceKey ?? "", request.Event, request.Link);
        var mirror = new GoogleMirrorApply(_events, _calendars, _calendarAccess, _pacer, context, apply, settings);
        return (request.Correction, request.Listed, request.Event, request.Link) switch
        {
            (TargetCorrection.Recreate, var listed, { } shaped, { } link) when request.SourceKey is not null => mirror.RecreateAsync(listed, shaped, link, cancellationToken),
            (TargetCorrection.Overwrite, { } listed, { } shaped, { } link) when request.SourceKey is not null => mirror.OverwriteAsync(listed, shaped, link, cancellationToken),
            (TargetCorrection.RemoveOrphan, { } listed, _, _) => mirror.RemoveOrphanAsync(listed, cancellationToken),
            _ => throw new ArgumentException($"A {request.Correction} check lacks what it needs.", nameof(request)),
        };
    }
}

// The settings of a node that passed validation.
public sealed record GoogleCalendarMirrorSettings(string CalendarId, string CalendarName, ReminderMode Reminders, bool MarkerEnabled, int MarkerDelayMinutes)
{
    public const string CalendarIdName = "calendarId";
    public const string CalendarNameName = "calendarName";
    public const string RemindersName = "reminders";
    public const string MarkerEnabledName = "markerEnabled";
    public const string MarkerDelayMinutesName = "markerDelayMinutes";
    public const string RemindersNone = "none";
    public const string RemindersCalendarDefault = "calendarDefault";

    public static GoogleCalendarMirrorSettings Read(JsonElement settings) => new(
        settings.GetProperty(CalendarIdName).GetString()!,
        settings.GetProperty(CalendarNameName).GetString()!,
        settings.GetProperty(RemindersName).GetString() == RemindersCalendarDefault ? ReminderMode.CalendarDefault : ReminderMode.None,
        settings.GetProperty(MarkerEnabledName).GetBoolean(),
        settings.GetProperty(MarkerDelayMinutesName).GetInt32());
}
