using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Graph;

namespace CretFlow.Connectors.Microsoft365.Flows;

// The trigger of the calendar mirror: the changes of the default calendar of a Microsoft 365 account, inside a window
// of days back and days ahead (REQ-019, REQ-020), as batches of upserts, confirmed removals and unreadable items
// (REQ-024). Its cursor (Microsoft365Cursor) is opaque to the kernel. A re-baseline, a missing cursor, one the trigger
// cannot read or one read under other settings starts a new round; a rejected delta state starts one in the same read
// (REQ-025, REQ-026).
public sealed class Microsoft365CalendarChangesNodeType(IGraphCalendarClient graph) : ITriggerNode
{
    private readonly IGraphCalendarClient _graph = graph;

    public const string TypeKey = "microsoft365.calendar.changes";

    // REQ-019: the MVP reads only the default calendar, and the settings say so.
    public const string Description = "Reads the default calendar of the connected Microsoft 365 account only. Appointments in its other calendars are not read.";

    private static readonly NodeSettingsDeclaration Declaration = new(Description,
    [
        new IntegerSetting(Microsoft365CalendarChangesSettings.DaysBackName, "Days back", Default: 7, Minimum: 0, Maximum: 90),
        new IntegerSetting(Microsoft365CalendarChangesSettings.DaysAheadName, "Days ahead", Default: 120, Minimum: 1, Maximum: 365),
        new IntegerSetting(Microsoft365CalendarChangesSettings.IntervalMinutesName, "Interval in minutes", Default: 2, Minimum: 1, Maximum: 1440),
    ]);

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Trigger;

    public string? ConnectionProvider => ProviderKeys.Microsoft365;

    public JsonElement SettingsSchema => Declaration.Schema;

    public JsonElement DefaultSettings => Declaration.Defaults;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => Declaration.Validate(settings);

    public Task<TriggerResult> ReadAsync(TriggerRequest request, INodeRunContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var settings = Microsoft365CalendarChangesSettings.Read(request.Settings);
        var read = new Microsoft365CalendarRead(_graph, context, request.ConnectionId);
        if (request.CursorJson is null)
        {
            return read.SnapshotAsync(settings, SnapshotReason.NoCursor, cancellationToken);
        }

        if (request.ReadMode == ReadMode.Rebaseline)
        {
            return read.SnapshotAsync(settings, SnapshotReason.Scheduled, cancellationToken);
        }

        // A cursor this trigger did not write, or a link it cannot read, is a state Graph would reject.
        if (Microsoft365Cursor.Read(request.CursorJson) is not { } cursor || !GraphLink.TryCreate(cursor.DeltaLink, out var deltaLink))
        {
            return read.SnapshotAsync(settings, SnapshotReason.DeltaRejected, cancellationToken);
        }

        if (!cursor.Fits(settings, context.Time.GetUtcNow().UtcDateTime.Date))
        {
            return read.SnapshotAsync(settings, SnapshotReason.Scheduled, cancellationToken);
        }

        return read.OrdinaryAsync(cursor, deltaLink, settings, cancellationToken);
    }

    public Task<SourceItem> ReadOneAsync(Guid connectionId, string sourceKey, INodeRunContext context, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourceKey);
        ArgumentNullException.ThrowIfNull(context);
        return new Microsoft365CalendarRead(_graph, context, connectionId).ReadOneAsync(sourceKey, cancellationToken);
    }
}

// The settings of a node that passed validation.
public sealed record Microsoft365CalendarChangesSettings(int DaysBack, int DaysAhead, int IntervalMinutes)
{
    public const string DaysBackName = "daysBack";
    public const string DaysAheadName = "daysAhead";
    public const string IntervalMinutesName = "intervalMinutes";

    public static Microsoft365CalendarChangesSettings Read(JsonElement settings) => new(
        settings.GetProperty(DaysBackName).GetInt32(),
        settings.GetProperty(DaysAheadName).GetInt32(),
        settings.GetProperty(IntervalMinutesName).GetInt32());
}
