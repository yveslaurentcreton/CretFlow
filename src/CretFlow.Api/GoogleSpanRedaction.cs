using System.Collections.Frozen;
using System.Diagnostics;
using CretFlow.Connectors.Google;
using OpenTelemetry.Instrumentation.Http;

namespace CretFlow.Api;

// The Calendar API puts the calendar id in the path, and a primary calendar's id is the owner's address; event ids
// follow it. The HTTP client spans carry the path in url.full (the runtime redacts only the query), so for the Google
// host every path segment that is not one of the API's own words is replaced before the span is exported (REQ-060,
// decided in S-039): a span says which operation was called, never on which calendar or event.
internal static class GoogleSpanRedaction
{
    public const string UrlFull = "url.full";
    public const string Redacted = "-";

    // The words of the Calendar API's paths that CretFlow calls; any other segment is an id.
    private static readonly FrozenSet<string> Words = FrozenSet.Create(
        StringComparer.Ordinal,
        "calendar",
        "v3",
        "calendars",
        "events",
        "users",
        "me",
        "calendarList");

    // Set at the start, and again at the end and on a failure, so that whatever the runtime set in between is replaced.
    public static void Configure(HttpClientTraceInstrumentationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.EnrichWithHttpRequestMessage = (activity, request) => Redact(activity, request.RequestUri);
        options.EnrichWithHttpResponseMessage = (activity, response) => Redact(activity, response.RequestMessage?.RequestUri);
        options.EnrichWithException = (activity, _) => Redact(activity, uri: null);
    }

    public static void Redact(Activity activity, Uri? uri)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (uri is null && activity.GetTagItem(UrlFull) is string full)
        {
            Uri.TryCreate(full, UriKind.Absolute, out uri);
        }

        if (uri is { IsAbsoluteUri: true } && string.Equals(uri.Host, GoogleCalendarApi.Host, StringComparison.OrdinalIgnoreCase))
        {
            activity.SetTag(UrlFull, Of(uri));
        }
    }

    // The address with every id in its path replaced and its query, if any, as the runtime redacts it.
    public static string Of(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var segments = uri.AbsolutePath.Split('/').Select(segment => segment.Length == 0 || Words.Contains(segment) ? segment : Redacted);
        var query = uri.Query.Length > 1 ? "?*" : "";
        return $"{uri.Scheme}://{uri.Authority}{string.Join('/', segments)}{query}";
    }
}
