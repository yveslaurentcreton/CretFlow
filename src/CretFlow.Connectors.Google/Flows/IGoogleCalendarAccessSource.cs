using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Google.Flows;

// The calendar access of a Google connection, which decides how one calendar is read (IGoogleCalendarListClient
// .GetCalendarAsync). The host answers it from the stored connection; null when there is no such Google connection.
public interface IGoogleCalendarAccessSource
{
    Task<CalendarAccess?> FindCalendarAccessAsync(Guid connectionId, CancellationToken cancellationToken);
}
