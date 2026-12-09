using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Api.Connections;

// The calendars a Google connection can write to (REQ-014). Under owned access, the calendars the account owns, from
// Google; a calendar only shared with the account is never listed. Under created access, the calendars CretFlow
// created, since Google offers no list under that scope. Either list needs a connected connection. Primary first,
// then by name.
internal sealed class ListConnectionCalendars(IConnectionRepository connections, GoogleCalendarCalls calls)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly GoogleCalendarCalls _calls = calls;

    public async Task<ListConnectionCalendarsOutcome> ExecuteAsync(Guid id, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (connection is null || connection.Provider != ProviderKeys.Google)
        {
            return new ListConnectionCalendarsOutcome.NotFound();
        }

        if (GoogleCalendarCalls.StateFailure(connection) is { } stateFailure)
        {
            return new ListConnectionCalendarsOutcome.Failed(stateFailure);
        }

        var targetCalendarId = connection.TargetCalendarId;
        if (connection.CalendarAccess is CalendarAccess.Created)
        {
            return Listed(connection.Calendars.Select(calendar => new GoogleCalendar(calendar.CalendarId, calendar.Name, Primary: false)), targetCalendarId);
        }

        return await _calls.ListOwnedAsync(id, cancellationToken) switch
        {
            CalendarCall.Answered { Answer: GoogleCalendarAnswer.Calendars calendars } => Listed(calendars.Items, targetCalendarId),
            CalendarCall.Failed failed => new ListConnectionCalendarsOutcome.Failed(failed.Failure),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static ListConnectionCalendarsOutcome.Listed Listed(IEnumerable<GoogleCalendar> calendars, string? targetCalendarId) =>
        new(
            [.. calendars
                .OrderByDescending(calendar => calendar.Primary)
                .ThenBy(calendar => calendar.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(calendar => calendar.Id, StringComparer.Ordinal)],
            targetCalendarId);
}

internal abstract record ListConnectionCalendarsOutcome
{
    private ListConnectionCalendarsOutcome()
    {
    }

    public sealed record Listed(IReadOnlyList<GoogleCalendar> Calendars, string? TargetCalendarId) : ListConnectionCalendarsOutcome;

    // No such connection, or not a Google connection.
    public sealed record NotFound : ListConnectionCalendarsOutcome;

    public sealed record Failed(CalendarCallFailure Failure) : ListConnectionCalendarsOutcome;
}
