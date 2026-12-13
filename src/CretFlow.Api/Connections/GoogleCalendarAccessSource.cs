using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Connections;

// The Google mirror action's question for the calendar access of its connection. Read without tracking, so that the
// run's unit of work, which saves per item, never holds the connection.
internal sealed class GoogleCalendarAccessSource(CretFlowDbContext database) : IGoogleCalendarAccessSource
{
    private readonly CretFlowDbContext _database = database;

    public Task<CalendarAccess?> FindCalendarAccessAsync(Guid connectionId, CancellationToken cancellationToken) =>
        _database.Connections.AsNoTracking()
            .Where(connection => connection.Id == connectionId && connection.Provider == ProviderKeys.Google)
            .Select(connection => connection.CalendarAccess)
            .FirstOrDefaultAsync(cancellationToken);
}
