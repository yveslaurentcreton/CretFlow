using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows.Shape;

// The content hash of a mirror (REQ-039): SHA-256 over a canonical form of every mapped field, not of the source event,
// so a change the mapping drops (a category, a changeKey, another attendee's answer) gives the same hash. The form is
// fixed: each field by name in a fixed order, texts with their length so no text can run into the next field, null
// distinct from empty, times in the invariant round-trip form, enums by name. The hash is stored with each link, so a
// change of this form makes every mirror be written once more; the version in the first line says which form it is.
internal static class MirrorContentHash
{
    private const string FormVersion = "cretflow.mirror.v1";

    // Lower-case hexadecimal, 64 characters. ContentHash itself is not part of what it hashes.
    public static string Compute(MirrorEvent mirror)
    {
        ArgumentNullException.ThrowIfNull(mirror);
        var form = new StringBuilder(256 + (mirror.Description?.Length ?? 0));
        form.Append(FormVersion).Append('\n');
        Add(form, "title", mirror.Title);
        Add(form, "start", mirror.Start);
        Add(form, "end", mirror.End);
        Add(form, "transparency", mirror.Transparency.ToString());
        Add(form, "visibility", mirror.Visibility.ToString());
        Add(form, "location", mirror.Location);
        Add(form, "description", mirror.Description);
        Add(form, "sourceUrl", mirror.SourceUrl);
        Add(form, "reminders", mirror.Reminders.ToString());
        Add(form, "recordedTitle", mirror.RecordedTitle);
        Add(form, "recordedLocation", mirror.RecordedLocation);
        Add(form, "responseState", mirror.ResponseState.ToString());
        Add(form, "mark", mirror.Mark.ToString());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(form.ToString())));
    }

    private static void Add(StringBuilder form, string name, string? value)
    {
        form.Append(name).Append('=');
        if (value is null)
        {
            form.Append('~');
        }
        else
        {
            form.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }

        form.Append('\n');
    }

    private static void Add(StringBuilder form, string name, MirrorTime time) =>
        Add(form, name, time.Date is { } date
            ? "date " + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "utc " + time.Utc!.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
}
