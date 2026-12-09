using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Api.Connections;

// Why a calendar request of a Google connection could not reach Google or was refused there. Reason is set for
// ReauthorizationRequired.
internal sealed record CalendarCallFailure(CalendarCallFailureKind Kind, ReauthorizationReason? Reason = null);

internal enum CalendarCallFailureKind
{
    // Never authorized; the owner authorizes it first.
    NotConnected,

    ReauthorizationRequired,

    // No access token for now, Google did not answer a read in time, or Google refused for a rate limit: nothing
    // changed, a later request may succeed.
    TemporarilyUnavailable,

    // The insert was sent but got no usable answer (no answer, a timeout, 408, 5xx, an unreadable answer): Google may
    // have created the calendar all the same, so trying again may create a second one.
    InsertUnanswered,

    // Google refused the access token or the permission.
    Refused,
}

// The steps the calendar use cases share: the connection's state, the Calendar API calls with an access token from
// the token source, and what a failed call means. The token travels to the client only; a token Google refuses is
// forgotten, so the next request refreshes it.
internal sealed partial class GoogleCalendarCalls(
    IAccessTokenSource accessTokenSource,
    AccessTokenCache accessTokens,
    IGoogleCalendarListClient calendarApi,
    ILogger<GoogleCalendarCalls> logger)
{
    private readonly IAccessTokenSource _accessTokenSource = accessTokenSource;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly IGoogleCalendarListClient _calendarApi = calendarApi;
    private readonly ILogger<GoogleCalendarCalls> _logger = logger;

    // The calendars the account owns.
    public Task<CalendarCall> ListOwnedAsync(Guid connectionId, CancellationToken cancellationToken) =>
        CallAsync(connectionId, "the calendar list", (token, cancellation) => _calendarApi.ListOwnedCalendarsAsync(token, cancellation), cancellationToken);

    // Sent once. The access token is had on the request's token; the insert itself is sent on sendToken, which the
    // caller does not tie to the browser. When no answer came, Google may have created the calendar all the same.
    public Task<CalendarCall> CreateAsync(Guid connectionId, string name, CancellationToken cancellationToken, CancellationToken sendToken) =>
        CallAsync(connectionId, InsertOperation, (token, cancellation) => _calendarApi.CreateCalendarAsync(token, name, cancellation), cancellationToken, sendToken);

    private const string InsertOperation = "the calendar insert";

    private async Task<CalendarCall> CallAsync(
        Guid connectionId,
        string operation,
        Func<string, CancellationToken, Task<GoogleCalendarAnswer>> call,
        CancellationToken cancellationToken,
        CancellationToken? sendToken = null)
    {
        var token = await _accessTokenSource.GetAccessTokenAsync(connectionId, cancellationToken);
        if (token is not AccessTokenResult.Issued issued)
        {
            return new CalendarCall.Failed(TokenFailure(token));
        }

        GoogleCalendarAnswer answer;
        try
        {
            answer = await call(issued.AccessToken, sendToken ?? cancellationToken);
        }
        catch (OperationCanceledException) when (operation == InsertOperation && sendToken is { IsCancellationRequested: true })
        {
            // The application stops while the insert is in flight.
            answer = new GoogleCalendarAnswer.Unavailable("no answer before the application stopped");
        }

        return answer is GoogleCalendarAnswer.Calendars or GoogleCalendarAnswer.Calendar
            ? new CalendarCall.Answered(answer)
            : new CalendarCall.Failed(GoogleFailure(connectionId, operation, answer));
    }

    // Null for a connected connection.
    public static CalendarCallFailure? StateFailure(Connection connection) => connection.State switch
    {
        ConnectionState.Connected => null,
        ConnectionState.ReauthorizationRequired => new(CalendarCallFailureKind.ReauthorizationRequired, connection.Reason),
        _ => new(CalendarCallFailureKind.NotConnected),
    };

    private static CalendarCallFailure TokenFailure(AccessTokenResult result) => result switch
    {
        AccessTokenResult.ReauthorizationRequired required => new(CalendarCallFailureKind.ReauthorizationRequired, required.Reason),
        AccessTokenResult.NotConnected => new(CalendarCallFailureKind.NotConnected),
        _ => new(CalendarCallFailureKind.TemporarilyUnavailable),
    };

    private CalendarCallFailure GoogleFailure(Guid connectionId, string operation, GoogleCalendarAnswer answer)
    {
        switch (answer)
        {
            case GoogleCalendarAnswer.Refused refused:
                LogRefused(_logger, operation, connectionId, refused.StatusCode, refused.Reason);
                if (refused.StatusCode == StatusCodes.Status401Unauthorized)
                {
                    _accessTokens.Forget(connectionId);
                }

                return new(CalendarCallFailureKind.Refused);
            case GoogleCalendarAnswer.Unavailable { RateLimited: false } unavailable when operation == InsertOperation:
                LogInsertUnanswered(_logger, connectionId, unavailable.Cause);
                return new(CalendarCallFailureKind.InsertUnanswered);
            case GoogleCalendarAnswer.Unavailable unavailable:
                LogUnavailable(_logger, operation, connectionId, unavailable.Cause);
                return new(CalendarCallFailureKind.TemporarilyUnavailable);
            case { } other when operation == InsertOperation:
                LogInsertUnanswered(_logger, connectionId, other.GetType().Name);
                return new(CalendarCallFailureKind.InsertUnanswered);
            default:
                LogUnexpected(_logger, operation, connectionId, answer.GetType().Name);
                return new(CalendarCallFailureKind.TemporarilyUnavailable);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Calendar API refused {Operation} for connection {ConnectionId}: {StatusCode} {Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, Guid connectionId, int statusCode, string? reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Calendar API is unavailable for {Operation} of connection {ConnectionId}: {Cause}")]
    private static partial void LogUnavailable(ILogger logger, string operation, Guid connectionId, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The calendar insert for connection {ConnectionId} got no usable answer ({Cause}); Google may have created the calendar")]
    private static partial void LogInsertUnanswered(ILogger logger, Guid connectionId, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Calendar API gave {Operation} of connection {ConnectionId} an unexpected answer: {Answer}")]
    private static partial void LogUnexpected(ILogger logger, string operation, Guid connectionId, string answer);
}

internal abstract record CalendarCall
{
    private CalendarCall()
    {
    }

    // Calendars for a list, Calendar for an insert.
    public sealed record Answered(GoogleCalendarAnswer Answer) : CalendarCall;

    public sealed record Failed(CalendarCallFailure Failure) : CalendarCall;
}
