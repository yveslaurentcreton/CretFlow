using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Api.Connections;

// Creates a calendar at Google for a connection with created access, stores it as one of the connection's calendars
// and makes it the target (REQ-014). The insert at Google is sent once, without holding the connection's tracked state.
// A save that loses to another writer of the connection (a refresh, a re-authorization) is tried once more on fresh
// data; the insert is never repeated. From the moment the insert is sent, the call and the store run on the
// application's stopping token, not the request's: a browser that leaves does not cut a calendar Google created off
// from CretFlow. When the calendar cannot be stored, its id (never its name) is logged, so the owner can find it.
internal sealed partial class CreateConnectionCalendar(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    GoogleCalendarCalls calls,
    IHostApplicationLifetime lifetime,
    ILogger<CreateConnectionCalendar> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly GoogleCalendarCalls _calls = calls;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly ILogger<CreateConnectionCalendar> _logger = logger;

    public async Task<CreateConnectionCalendarOutcome> ExecuteAsync(Guid id, CreateConnectionCalendarRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name!.Trim();
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (connection is null || connection.Provider != ProviderKeys.Google)
        {
            return new CreateConnectionCalendarOutcome.NotFound();
        }

        if (GoogleCalendarCalls.StateFailure(connection) is { } stateFailure)
        {
            return new CreateConnectionCalendarOutcome.Failed(stateFailure);
        }

        if (connection.CalendarAccess is not CalendarAccess.Created)
        {
            return new CreateConnectionCalendarOutcome.NotCreatedAccess();
        }

        _unitOfWork.DiscardChanges();
        var stopping = _lifetime.ApplicationStopping;
        var call = await _calls.CreateAsync(id, name, cancellationToken, stopping);
        if (call is not CalendarCall.Answered { Answer: GoogleCalendarAnswer.Calendar { Item: var created } })
        {
            return new CreateConnectionCalendarOutcome.Failed(((CalendarCall.Failed)call).Failure);
        }

        try
        {
            return await StoreOnFreshDataAsync(id, created.Id, name, stopping);
        }
        catch (Exception exception)
        {
            // A database error or a stop of the application: the calendar exists at Google all the same. Only the
            // exception's type is logged; its message is not guaranteed to leave stored values out.
            _unitOfWork.DiscardChanges();
            LogStoreFailed(_logger, created.Id, id, exception.GetType().Name);
            return new CreateConnectionCalendarOutcome.NotStored(created.Id);
        }
    }

    private async Task<CreateConnectionCalendarOutcome> StoreOnFreshDataAsync(Guid id, string calendarId, string name, CancellationToken cancellationToken)
    {
        try
        {
            return await StoreAsync(id, calendarId, name, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }

        try
        {
            return await StoreAsync(id, calendarId, name, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            LogNotStored(_logger, calendarId, id);
            return new CreateConnectionCalendarOutcome.Conflict();
        }
    }

    private async Task<CreateConnectionCalendarOutcome> StoreAsync(Guid id, string calendarId, string name, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (connection is null)
        {
            LogWithoutConnection(_logger, calendarId, id);
            return new CreateConnectionCalendarOutcome.NotFound();
        }

        // A re-authorization in between may have changed the calendar access; the calendar is then not stored.
        if (connection.RecordCreatedCalendar(calendarId, name) is not ConnectionChange.Applied)
        {
            _unitOfWork.DiscardChanges();
            LogNotStored(_logger, calendarId, id);
            return new CreateConnectionCalendarOutcome.Conflict();
        }

        connection.ChooseTargetCalendar(calendarId, name);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogCreated(_logger, id);
        return new CreateConnectionCalendarOutcome.Created(new GoogleCalendar(calendarId, name, Primary: false));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A calendar was created at Google for connection {ConnectionId} and made its target")]
    private static partial void LogCreated(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar {CalendarId} was created at Google, but connection {ConnectionId} was removed before it was stored; the calendar has no connection")]
    private static partial void LogWithoutConnection(ILogger logger, string calendarId, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar {CalendarId} was created at Google, but connection {ConnectionId} changed while it was stored; the calendar was not stored")]
    private static partial void LogNotStored(ILogger logger, string calendarId, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Calendar {CalendarId} was created at Google for connection {ConnectionId}, but CretFlow could not store it: {ExceptionType}")]
    private static partial void LogStoreFailed(ILogger logger, string calendarId, Guid connectionId, string exceptionType);
}

internal sealed record CreateConnectionCalendarRequest(string? Name);

internal abstract record CreateConnectionCalendarOutcome
{
    private CreateConnectionCalendarOutcome()
    {
    }

    public sealed record Created(GoogleCalendar Calendar) : CreateConnectionCalendarOutcome;

    // No such connection, or not a Google connection; also when it was removed while Google created the calendar.
    public sealed record NotFound : CreateConnectionCalendarOutcome;

    // The connection uses calendars the owner owns; CretFlow creates none for it.
    public sealed record NotCreatedAccess : CreateConnectionCalendarOutcome;

    public sealed record Failed(CalendarCallFailure Failure) : CreateConnectionCalendarOutcome;

    // Google created the calendar, but the connection changed twice, or its calendar access changed, while CretFlow
    // stored it.
    public sealed record Conflict : CreateConnectionCalendarOutcome;

    // Google created the calendar, but storing it failed for another reason (a database error, a stop).
    public sealed record NotStored(string CalendarId) : CreateConnectionCalendarOutcome;
}
