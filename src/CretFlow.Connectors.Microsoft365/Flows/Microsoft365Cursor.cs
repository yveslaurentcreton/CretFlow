using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CretFlow.Connectors.Microsoft365.Flows;

// The trigger's position, opaque to the kernel: the round's delta link exactly as Graph sent it (GraphLink.Value, never
// a Uri, which would change escapes such as %7E) and the round's window, which Graph fixed when the round started. The
// link carries the round's token, so ToString never shows it.
public sealed record Microsoft365Cursor(string DeltaLink, DateTime WindowStartUtc, DateTime WindowEndUtc)
{
    private const string DeltaLinkName = "deltaLink";
    private const string WindowStartName = "windowStartUtc";
    private const string WindowEndName = "windowEndUtc";
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(DeltaLinkName, DeltaLink);
            writer.WriteString(WindowStartName, WindowStartUtc.ToString(TimeFormat, CultureInfo.InvariantCulture));
            writer.WriteString(WindowEndName, WindowEndUtc.ToString(TimeFormat, CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // Null for anything this trigger did not write; never throws.
    public static Microsoft365Cursor? Read(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(DeltaLinkName, out var deltaLink)
                || deltaLink.ValueKind != JsonValueKind.String
                || Time(root, WindowStartName) is not { } start
                || Time(root, WindowEndName) is not { } end
                || end <= start)
            {
                return null;
            }

            return new Microsoft365Cursor(deltaLink.GetString()!, start, end);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Whether the round was read under these settings: its window is the one they give on the round's day, and that
    // day is not later than today. A definition saved during a run can leave a cursor of the old window behind.
    public bool Fits(Microsoft365CalendarChangesSettings settings, DateTime todayUtc)
    {
        var window = Microsoft365Window.On(WindowStartUtc.AddDays(settings.DaysBack), settings);
        return WindowStartUtc.TimeOfDay == TimeSpan.Zero
            && window.StartUtc == WindowStartUtc
            && window.EndUtc == WindowEndUtc
            && WindowStartUtc.AddDays(settings.DaysBack) <= todayUtc;
    }

    public override string ToString() => nameof(Microsoft365Cursor);

    private static DateTime? Time(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && DateTime.TryParseExact(value.GetString(), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
                ? time
                : null;
}
