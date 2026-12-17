using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Connections;

// The calendars of a Google connection and its target calendar. A connection that is not connected answers 409 with
// its state; no access token for now, or Google not answering, 503 (for an insert sent without a usable answer, with
// calendarMayExist); Google refusing CretFlow's access, 502.
internal static class ConnectionCalendarEndpoints
{
    // The titles of the refusals, as the step Calendar of the wizard shows them; the Google setup guide quotes each one
    // the wizard can meet (SetupGuideMessagesTests).
    internal const string NotCreatedAccessTitle = "This connection uses calendars you own; CretFlow creates calendars only for a connection with created access.";
    internal const string CreatedButConnectionChangedTitle = "Google created the calendar, but the connection changed while CretFlow stored it. Delete the calendar in Google Calendar and try again.";
    internal const string CreatedButNotStoredTitle = "Google created the calendar, but CretFlow could not store it. Find it in Google Calendar before you try again.";
    internal const string TargetChangedTitle = "The connection changed while this request ran. Reload it and try again.";
    internal const string NotConnectedTitle = "The connection is not connected yet. Authorize it first.";
    internal const string ReauthorizationRequiredTitle = "The connection must be re-authorized.";
    internal const string TemporarilyUnavailableTitle = "Google cannot be reached right now. Try again in a moment.";
    internal const string InsertUnansweredTitle = "Google did not answer in a usable way, but it may have created the calendar all the same. Look in Google Calendar before you try again.";
    internal const string RefusedTitle = "Google refused CretFlow's access to the calendars. Try again; if this persists, re-authorize the connection.";

    public static IEndpointRouteBuilder MapConnectionCalendarEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var connections = endpoints.MapConnectionsGroup();
        connections.MapGet("/{id:guid}/calendars", ListAsync);
        connections.MapPost("/{id:guid}/calendars", CreateAsync);
        connections.MapPut("/{id:guid}/target-calendar", ChooseTargetAsync);
        return endpoints;
    }

    private static async Task<Results<Ok<ListConnectionCalendarsResponse>, NotFound, ProblemHttpResult>> ListAsync(
        Guid id,
        ListConnectionCalendars listCalendars,
        CancellationToken cancellationToken)
    {
        var outcome = await listCalendars.ExecuteAsync(id, cancellationToken);
        return outcome switch
        {
            ListConnectionCalendarsOutcome.Listed listed => TypedResults.Ok(new ListConnectionCalendarsResponse(
                [.. listed.Calendars.Select(calendar => new ListConnectionCalendarsResponse.Calendar(calendar.Id, calendar.Name, calendar.Primary, calendar.Id == listed.TargetCalendarId))])),
            ListConnectionCalendarsOutcome.NotFound => TypedResults.NotFound(),
            ListConnectionCalendarsOutcome.Failed failed => Problem(failed.Failure),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<Created<CreateConnectionCalendarResponse>, ValidationProblem, NotFound, ProblemHttpResult>> CreateAsync(
        Guid id,
        CreateConnectionCalendarRequest request,
        IValidator<CreateConnectionCalendarRequest> validator,
        CreateConnectionCalendar createCalendar,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await createCalendar.ExecuteAsync(id, request, cancellationToken);
        return outcome switch
        {
            CreateConnectionCalendarOutcome.Created created => TypedResults.Created(
                $"/api/connections/{id}/calendars",
                new CreateConnectionCalendarResponse(created.Calendar.Id, created.Calendar.Name)),
            CreateConnectionCalendarOutcome.NotFound => TypedResults.NotFound(),
            CreateConnectionCalendarOutcome.NotCreatedAccess => TypedResults.Problem(
                title: NotCreatedAccessTitle,
                statusCode: StatusCodes.Status409Conflict),
            CreateConnectionCalendarOutcome.Failed failed => Problem(failed.Failure),
            CreateConnectionCalendarOutcome.Conflict => TypedResults.Problem(
                title: CreatedButConnectionChangedTitle,
                statusCode: StatusCodes.Status409Conflict),
            CreateConnectionCalendarOutcome.NotStored notStored => TypedResults.Problem(
                title: CreatedButNotStoredTitle,
                statusCode: StatusCodes.Status500InternalServerError,
                extensions: new Dictionary<string, object?> { ["calendarCreated"] = true, ["calendarId"] = notStored.CalendarId }),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<NoContent, ValidationProblem, NotFound, ProblemHttpResult>> ChooseTargetAsync(
        Guid id,
        ChooseTargetCalendarRequest request,
        IValidator<ChooseTargetCalendarRequest> validator,
        ChooseTargetCalendar chooseTarget,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await chooseTarget.ExecuteAsync(id, request, cancellationToken);
        return outcome switch
        {
            ChooseTargetCalendarOutcome.Chosen => TypedResults.NoContent(),
            ChooseTargetCalendarOutcome.NotFound => TypedResults.NotFound(),
            ChooseTargetCalendarOutcome.UnknownCalendar => TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["calendarId"] = ["Choose a calendar from the connection's list."],
            }),
            ChooseTargetCalendarOutcome.Failed failed => Problem(failed.Failure),
            ChooseTargetCalendarOutcome.Conflict => TypedResults.Problem(
                title: TargetChangedTitle,
                statusCode: StatusCodes.Status409Conflict),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static ProblemHttpResult Problem(CalendarCallFailure failure) => failure.Kind switch
    {
        CalendarCallFailureKind.NotConnected => TypedResults.Problem(
            title: NotConnectedTitle,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["state"] = ConnectionApiValues.Of(ConnectionState.Pending) }),
        CalendarCallFailureKind.ReauthorizationRequired => TypedResults.Problem(
            title: ReauthorizationRequiredTitle,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                ["state"] = ConnectionApiValues.Of(ConnectionState.ReauthorizationRequired),
                ["reason"] = ConnectionApiValues.Of(failure.Reason),
            }),
        CalendarCallFailureKind.TemporarilyUnavailable => TypedResults.Problem(
            title: TemporarilyUnavailableTitle,
            statusCode: StatusCodes.Status503ServiceUnavailable),
        CalendarCallFailureKind.InsertUnanswered => TypedResults.Problem(
            title: InsertUnansweredTitle,
            statusCode: StatusCodes.Status503ServiceUnavailable,
            extensions: new Dictionary<string, object?> { ["calendarMayExist"] = true }),
        CalendarCallFailureKind.Refused => TypedResults.Problem(
            title: RefusedTitle,
            statusCode: StatusCodes.Status502BadGateway),
        _ => throw new System.Diagnostics.UnreachableException(),
    };
}

internal sealed record ListConnectionCalendarsResponse(IReadOnlyList<ListConnectionCalendarsResponse.Calendar> Calendars)
{
    // Target is true for the connection's target calendar.
    internal sealed record Calendar(string Id, string Name, bool Primary, bool Target);
}

internal sealed record CreateConnectionCalendarResponse(string Id, string Name);

internal sealed class CreateConnectionCalendarRequestValidator : AbstractValidator<CreateConnectionCalendarRequest>
{
    public CreateConnectionCalendarRequestValidator()
    {
        RuleFor(request => request.Name)
            .Must(name => name?.Trim().Length is >= 1 and <= ConnectionCalendar.NameMaximumLength)
            .WithMessage($"A calendar name has 1 to {ConnectionCalendar.NameMaximumLength} characters.");
    }
}

internal sealed class ChooseTargetCalendarRequestValidator : AbstractValidator<ChooseTargetCalendarRequest>
{
    public ChooseTargetCalendarRequestValidator()
    {
        RuleFor(request => request.CalendarId).NotEmpty().MaximumLength(ConnectionCalendar.CalendarIdMaximumLength);
    }
}
