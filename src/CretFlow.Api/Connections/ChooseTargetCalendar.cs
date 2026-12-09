using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Api.Connections;

// Makes one calendar of the connection's list the target (REQ-014): under created access one CretFlow created, under
// owned access one the account owns at Google. Google is asked first, without holding the connection's tracked state;
// a save that loses to another writer of the connection is tried once more on fresh data, and a second loss answers
// Conflict.
internal sealed partial class ChooseTargetCalendar(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    GoogleCalendarCalls calls,
    ILogger<ChooseTargetCalendar> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly GoogleCalendarCalls _calls = calls;
    private readonly ILogger<ChooseTargetCalendar> _logger = logger;

    public async Task<ChooseTargetCalendarOutcome> ExecuteAsync(Guid id, ChooseTargetCalendarRequest request, CancellationToken cancellationToken)
    {
        var calendarId = request.CalendarId!;
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (Refusal(connection) is { } refusal)
        {
            return refusal;
        }

        // Under owned access the calendar must be one the account owns now; Google's answer does not change on a retry.
        GoogleCalendar? owned = null;
        if (connection!.CalendarAccess is CalendarAccess.Owned)
        {
            _unitOfWork.DiscardChanges();
            var call = await _calls.ListOwnedAsync(id, cancellationToken);
            if (call is CalendarCall.Failed failed)
            {
                return new ChooseTargetCalendarOutcome.Failed(failed.Failure);
            }

            owned = ((GoogleCalendarAnswer.Calendars)((CalendarCall.Answered)call).Answer).Items.FirstOrDefault(calendar => calendar.Id == calendarId);
            if (owned is null)
            {
                return new ChooseTargetCalendarOutcome.UnknownCalendar();
            }
        }

        try
        {
            return await ChooseAsync(id, calendarId, owned, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }

        try
        {
            return await ChooseAsync(id, calendarId, owned, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new ChooseTargetCalendarOutcome.Conflict();
        }
    }

    private async Task<ChooseTargetCalendarOutcome> ChooseAsync(Guid id, string calendarId, GoogleCalendar? owned, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (Refusal(connection) is { } refusal)
        {
            return refusal;
        }

        // A re-authorization in between may have changed the calendar access; the calendar must fit the access now.
        var name = connection!.CalendarAccess switch
        {
            CalendarAccess.Owned => owned?.Name,
            _ => connection.Calendars.FirstOrDefault(calendar => calendar.CalendarId == calendarId)?.Name,
        };
        if (name is null)
        {
            return new ChooseTargetCalendarOutcome.UnknownCalendar();
        }

        connection.ChooseTargetCalendar(calendarId, name.Length > ConnectionCalendar.NameMaximumLength ? name[..ConnectionCalendar.NameMaximumLength] : name);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogChosen(_logger, id);
        return new ChooseTargetCalendarOutcome.Chosen();
    }

    private static ChooseTargetCalendarOutcome? Refusal(Connection? connection)
    {
        if (connection is null || connection.Provider != ProviderKeys.Google)
        {
            return new ChooseTargetCalendarOutcome.NotFound();
        }

        return GoogleCalendarCalls.StateFailure(connection) is { } stateFailure ? new ChooseTargetCalendarOutcome.Failed(stateFailure) : null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The target calendar of connection {ConnectionId} was chosen")]
    private static partial void LogChosen(ILogger logger, Guid connectionId);
}

internal sealed record ChooseTargetCalendarRequest(string? CalendarId);

internal abstract record ChooseTargetCalendarOutcome
{
    private ChooseTargetCalendarOutcome()
    {
    }

    public sealed record Chosen : ChooseTargetCalendarOutcome;

    // No such connection, or not a Google connection.
    public sealed record NotFound : ChooseTargetCalendarOutcome;

    // The calendar is not one of the connection's list.
    public sealed record UnknownCalendar : ChooseTargetCalendarOutcome;

    public sealed record Failed(CalendarCallFailure Failure) : ChooseTargetCalendarOutcome;

    // Another writer saved the connection twice while the target was chosen.
    public sealed record Conflict : ChooseTargetCalendarOutcome;
}
