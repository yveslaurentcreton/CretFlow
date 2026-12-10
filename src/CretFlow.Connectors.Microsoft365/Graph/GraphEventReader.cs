using System.Globalization;
using System.Text.Json;

namespace CretFlow.Connectors.Microsoft365.Graph;

// Reads Graph's JSON into GraphEvent and pages. Null stands for an answer that is not what Graph sends: one item that
// cannot be read makes the whole page unreadable, so no change is dropped without a trace. Never throws.
internal static class GraphEventReader
{
    public static JsonElement? Object(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A page carries a next link or a delta link, never both and never neither.
    public static DeltaPage? DeltaPage(JsonElement root)
    {
        if (!TryLink(root, "@odata.nextLink", out var nextLink) || !TryLink(root, "@odata.deltaLink", out var deltaLink) || (nextLink is null) == (deltaLink is null))
        {
            return null;
        }

        if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var events = new List<GraphEvent>();
        var removedIds = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("@removed", out _))
            {
                if (String(item, "id") is not { } removedId)
                {
                    return null;
                }

                removedIds.Add(removedId);
                continue;
            }

            if (Event(item) is not { } graphEvent)
            {
                return null;
            }

            events.Add(graphEvent);
        }

        return new DeltaPage(events, removedIds, nextLink, deltaLink);
    }

    public static InstancesPage? InstancesPage(JsonElement root)
    {
        if (!TryLink(root, "@odata.nextLink", out var nextLink) || !root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var events = new List<GraphEvent>();
        foreach (var item in value.EnumerateArray())
        {
            if (Event(item) is not { } graphEvent)
            {
                return null;
            }

            events.Add(graphEvent);
        }

        return new InstancesPage(events, nextLink);
    }

    public static GraphEvent? Event(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || item.TryGetProperty("@removed", out _)
            || String(item, "id") is not { } id
            || Time(item, "start") is not { } start
            || Time(item, "end") is not { } end)
        {
            return null;
        }

        return new GraphEvent
        {
            Id = id,
            Type = EventType(String(item, "type")),
            SeriesMasterId = String(item, "seriesMasterId"),
            ChangeKey = String(item, "changeKey"),
            StartUtc = start,
            EndUtc = end,
            IsAllDay = Boolean(item, "isAllDay"),
            Subject = String(item, "subject", allowEmpty: true),
            ShowAs = String(item, "showAs"),
            Sensitivity = String(item, "sensitivity"),
            Response = ObjectMember(item, "responseStatus") is { } responseStatus ? String(responseStatus, "response") : null,
            IsOrganizer = Boolean(item, "isOrganizer"),
            ResponseRequested = Boolean(item, "responseRequested"),
            IsCancelled = Boolean(item, "isCancelled"),
            Location = ObjectMember(item, "location") is { } location ? String(location, "displayName", allowEmpty: true) : null,
            OnlineMeetingJoinUrl = ObjectMember(item, "onlineMeeting") is { } onlineMeeting ? String(onlineMeeting, "joinUrl") : null,
            OrganizerName = ObjectMember(item, "organizer") is { } organizer && ObjectMember(organizer, "emailAddress") is { } emailAddress ? String(emailAddress, "name", allowEmpty: true) : null,
            AttendeeCount = item.TryGetProperty("attendees", out var attendees) && attendees.ValueKind == JsonValueKind.Array ? attendees.GetArrayLength() : null,
            HideAttendees = Boolean(item, "hideAttendees"),
            BodyContentType = ObjectMember(item, "body") is { } contentTypeBody ? String(contentTypeBody, "contentType") : null,
            BodyContent = ObjectMember(item, "body") is { } body ? String(body, "content", allowEmpty: true) : null,
        };
    }

    private static GraphEventType EventType(string? type) => type switch
    {
        "singleInstance" => GraphEventType.SingleInstance,
        "occurrence" => GraphEventType.Occurrence,
        "exception" => GraphEventType.Exception,
        "seriesMaster" => GraphEventType.SeriesMaster,
        _ => GraphEventType.Unknown,
    };

    // {"dateTime": "2026-12-14T09:00:00.0000000", "timeZone": "UTC"}: any other zone means the UTC preference was not
    // applied, and the time cannot be read as UTC.
    private static DateTime? Time(JsonElement item, string name)
    {
        if (ObjectMember(item, name) is not { } time
            || String(time, "timeZone") is not { } zone
            || !string.Equals(zone, "UTC", StringComparison.OrdinalIgnoreCase)
            || String(time, "dateTime") is not { } text
            || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value))
        {
            return null;
        }

        return value;
    }

    // False for a link member that is present but not an absolute http or https address; true with null when it is
    // absent. The scheme check keeps a path such as "/v1.0/..." unreadable on every platform: on Linux and macOS .NET
    // reads it as an absolute file address.
    private static bool TryLink(JsonElement root, string name, out Uri? link)
    {
        link = null;
        if (!root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(value.GetString(), UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        link = address;
        return true;
    }

    private static JsonElement? ObjectMember(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? String(JsonElement element, string name, bool allowEmpty = false) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text && (allowEmpty || text.Length > 0) ? text : null;

    private static bool? Boolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        } : null;
}

internal sealed record DeltaPage(IReadOnlyList<GraphEvent> Events, IReadOnlyList<string> RemovedIds, Uri? NextLink, Uri? DeltaLink);

internal sealed record InstancesPage(IReadOnlyList<GraphEvent> Events, Uri? NextLink);
