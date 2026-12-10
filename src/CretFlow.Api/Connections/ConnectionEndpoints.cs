using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Connections;

internal static class ConnectionEndpoints
{
    // {id:guid}, so that the setup paths of the providers under /api/connections/setup cannot be taken for an id.
    public static IEndpointRouteBuilder MapConnectionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var connections = endpoints.MapGroup("/api/connections");
        connections.MapGet("", ListAsync);
        connections.MapGet("/{id:guid}", GetAsync);
        connections.MapPost("", CreateAsync);
        connections.MapPatch("/{id:guid}", RenameAsync);
        connections.MapPut("/{id:guid}/secret", ReplaceSecretAsync);
        connections.MapDelete("/{id:guid}", RemoveAsync);
        connections.MapGet("/setup/microsoft365", GetMicrosoft365Setup);
        connections.MapGet("/setup/google", GetGoogleSetup);
        return endpoints;
    }

    private static async Task<Ok<ListConnectionsResponse>> ListAsync(ListConnections listConnections, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var connections = await listConnections.ExecuteAsync(cancellationToken);
        var today = Today(timeProvider);
        return TypedResults.Ok(new ListConnectionsResponse([.. connections.Select(connection => connection.ToListItem(today))]));
    }

    private static async Task<Results<Ok<GetConnectionResponse>, NotFound>> GetAsync(Guid id, GetConnection getConnection, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var connection = await getConnection.ExecuteAsync(id, cancellationToken);
        return connection is null ? TypedResults.NotFound() : TypedResults.Ok(connection.ToGetResponse(Today(timeProvider)));
    }

    // What the wizard shows before sign-in, from the profile that builds the requests, for CretFlow's public URL.
    private static Ok<Microsoft365SetupResponse> GetMicrosoft365Setup(Microsoft365AuthorizationProfile profile, IOptions<CretFlowOptions> options)
    {
        var facts = profile.GetSetupFacts(options.Value.PublicUri());
        return TypedResults.Ok(new Microsoft365SetupResponse(
            [.. facts.Shapes.Select(shape => new Microsoft365SetupResponse.Shape(
                ConnectionApiValues.Of(shape.Shape),
                shape.Platform,
                shape.RedirectUri.AbsoluteUri,
                ConnectionApiValues.Of(shape.Completion),
                shape.Allowed,
                shape.NotAllowedReason))],
            [.. facts.Permissions.Select(permission => new Microsoft365SetupResponse.Permission(permission.Name, permission.Meaning))]));
    }

    // The OAuth client to create, the redirect URIs with whether Google accepts them for CretFlow's public URL, and the
    // scopes of each calendar access, from the profile that builds the requests.
    private static Ok<GoogleSetupResponse> GetGoogleSetup(GoogleAuthorizationProfile profile, IOptions<CretFlowOptions> options)
    {
        var facts = profile.GetSetupFacts(options.Value.PublicUri());
        return TypedResults.Ok(new GoogleSetupResponse(
            facts.ClientType,
            [.. facts.Redirects.Select(redirect => new GoogleSetupResponse.Redirect(
                ConnectionApiValues.Of(redirect.Choice),
                redirect.RedirectUri.AbsoluteUri,
                ConnectionApiValues.Of(redirect.Completion),
                redirect.Allowed,
                redirect.NotAllowedReason))],
            [.. facts.CalendarAccesses.Select(access => new GoogleSetupResponse.CalendarAccess(
                ConnectionApiValues.Of(access.Access),
                [.. access.Permissions.Select(permission => new GoogleSetupResponse.Permission(permission.Scope, permission.Name, permission.Meaning))]))]));
    }

    private static async Task<Results<Created<CreateConnectionResponse>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        CreateConnectionRequest request,
        IValidator<CreateConnectionRequest> validator,
        CreateConnection createConnection,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await createConnection.ExecuteAsync(request, cancellationToken);
        return outcome switch
        {
            CreateConnectionOutcome.Created created => TypedResults.Created($"/api/connections/{created.Connection.Id}", created.Connection.ToCreateResponse(Today(timeProvider))),
            CreateConnectionOutcome.Invalid refused => TypedResults.ValidationProblem(refused.Errors),
            CreateConnectionOutcome.DuplicateLabel duplicate => DuplicateLabel(duplicate.Existing),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<NoContent, ValidationProblem, NotFound, ProblemHttpResult>> RenameAsync(
        Guid id,
        RenameConnectionRequest request,
        IValidator<RenameConnectionRequest> validator,
        RenameConnection renameConnection,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await renameConnection.ExecuteAsync(id, request, cancellationToken);
        return outcome switch
        {
            RenameConnectionOutcome.Renamed => TypedResults.NoContent(),
            RenameConnectionOutcome.NotFound => TypedResults.NotFound(),
            RenameConnectionOutcome.DuplicateLabel duplicate => DuplicateLabel(duplicate.Existing),
            RenameConnectionOutcome.Conflict => ChangedMeanwhile(),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<NoContent, ValidationProblem, NotFound, ProblemHttpResult>> ReplaceSecretAsync(
        Guid id,
        ReplaceConnectionSecretRequest request,
        IValidator<ReplaceConnectionSecretRequest> validator,
        ReplaceConnectionSecret replaceConnectionSecret,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await replaceConnectionSecret.ExecuteAsync(id, request, cancellationToken);
        return outcome switch
        {
            ReplaceConnectionSecretOutcome.Replaced => TypedResults.NoContent(),
            ReplaceConnectionSecretOutcome.NotFound => TypedResults.NotFound(),
            ReplaceConnectionSecretOutcome.Refused refused => TypedResults.ValidationProblem(refused.Errors),
            ReplaceConnectionSecretOutcome.Conflict => ChangedMeanwhile(),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RemoveAsync(Guid id, RemoveConnection removeConnection, CancellationToken cancellationToken)
    {
        var outcome = await removeConnection.ExecuteAsync(id, cancellationToken);
        return outcome switch
        {
            RemoveConnectionOutcome.Removed => TypedResults.NoContent(),
            RemoveConnectionOutcome.NotFound => TypedResults.NotFound(),
            RemoveConnectionOutcome.InUse => TypedResults.Problem(
                title: "A flow uses this connection. Remove the flow first.",
                statusCode: StatusCodes.Status409Conflict),
            RemoveConnectionOutcome.Conflict => ChangedMeanwhile(),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static ProblemHttpResult ChangedMeanwhile() => TypedResults.Problem(
        title: "The connection changed while this request ran. Reload it and try again.",
        statusCode: StatusCodes.Status409Conflict);

    private static ProblemHttpResult DuplicateLabel(Connection existing) => TypedResults.Problem(
        title: "Another connection has this label.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: new Dictionary<string, object?>
        {
            ["existingConnectionId"] = existing.Id,
            ["existingConnectionLabel"] = existing.Label,
        });

    private static DateOnly Today(TimeProvider timeProvider) => DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);

    private static string? ExpiryDateStatus(Connection connection) =>
        connection is { HasSecretExpiry: true, SecretExpiresOn: null } ? "unknown" : null;

    private static ListConnectionsResponse.Connection ToListItem(this Connection connection, DateOnly today)
    {
        return new ListConnectionsResponse.Connection
        {
            Id = connection.Id,
            Provider = connection.Provider,
            Label = connection.Label,
            ProviderSettings = new ListConnectionsResponse.Settings(
                ClientId: connection.ClientId,
                TenantId: connection.TenantId,
                Shape: ConnectionApiValues.Of(connection.Shape),
                CalendarAccess: ConnectionApiValues.Of(connection.CalendarAccess),
                RedirectChoice: ConnectionApiValues.Of(connection.RedirectChoice)),
            AccountName = connection.AccountName,
            State = ConnectionApiValues.Of(connection.State),
            Reason = ConnectionApiValues.Of(connection.Reason),
            ProviderCode = connection.ProviderCode,
            SecretSet = connection.ClientSecret is not null,
            SecretExpiresOn = connection.SecretExpiresOn,
            Warning = ConnectionApiValues.Of(connection.SecretWarningOn(today)),
            ExpiryDateStatus = ExpiryDateStatus(connection),
            GrantedScopes = Sorted(connection.GrantedScopes),
            RequiredScopes = Sorted(connection.RequiredScopes),
            ConsentedAt = connection.ConsentedAt,
            LastRefreshAt = connection.LastRefreshAt,
            GrantExpiresAt = connection.GrantExpiresAt,
            TargetCalendarId = connection.TargetCalendarId,
            TargetCalendarName = connection.TargetCalendarName,
        };
    }

    private static GetConnectionResponse ToGetResponse(this Connection connection, DateOnly today)
    {
        return new GetConnectionResponse
        {
            Id = connection.Id,
            Provider = connection.Provider,
            Label = connection.Label,
            ProviderSettings = new GetConnectionResponse.Settings(
                ClientId: connection.ClientId,
                TenantId: connection.TenantId,
                Shape: ConnectionApiValues.Of(connection.Shape),
                CalendarAccess: ConnectionApiValues.Of(connection.CalendarAccess),
                RedirectChoice: ConnectionApiValues.Of(connection.RedirectChoice)),
            AccountName = connection.AccountName,
            State = ConnectionApiValues.Of(connection.State),
            Reason = ConnectionApiValues.Of(connection.Reason),
            ProviderCode = connection.ProviderCode,
            SecretSet = connection.ClientSecret is not null,
            SecretExpiresOn = connection.SecretExpiresOn,
            Warning = ConnectionApiValues.Of(connection.SecretWarningOn(today)),
            ExpiryDateStatus = ExpiryDateStatus(connection),
            GrantedScopes = Sorted(connection.GrantedScopes),
            RequiredScopes = Sorted(connection.RequiredScopes),
            ConsentedAt = connection.ConsentedAt,
            LastRefreshAt = connection.LastRefreshAt,
            GrantExpiresAt = connection.GrantExpiresAt,
            TargetCalendarId = connection.TargetCalendarId,
            TargetCalendarName = connection.TargetCalendarName,
        };
    }

    private static CreateConnectionResponse ToCreateResponse(this Connection connection, DateOnly today)
    {
        return new CreateConnectionResponse
        {
            Id = connection.Id,
            Provider = connection.Provider,
            Label = connection.Label,
            ProviderSettings = new CreateConnectionResponse.Settings(
                ClientId: connection.ClientId,
                TenantId: connection.TenantId,
                Shape: ConnectionApiValues.Of(connection.Shape),
                CalendarAccess: ConnectionApiValues.Of(connection.CalendarAccess),
                RedirectChoice: ConnectionApiValues.Of(connection.RedirectChoice)),
            AccountName = connection.AccountName,
            State = ConnectionApiValues.Of(connection.State),
            Reason = ConnectionApiValues.Of(connection.Reason),
            ProviderCode = connection.ProviderCode,
            SecretSet = connection.ClientSecret is not null,
            SecretExpiresOn = connection.SecretExpiresOn,
            Warning = ConnectionApiValues.Of(connection.SecretWarningOn(today)),
            ExpiryDateStatus = ExpiryDateStatus(connection),
            GrantedScopes = Sorted(connection.GrantedScopes),
            RequiredScopes = Sorted(connection.RequiredScopes),
            ConsentedAt = connection.ConsentedAt,
            LastRefreshAt = connection.LastRefreshAt,
            GrantExpiresAt = connection.GrantExpiresAt,
            TargetCalendarId = connection.TargetCalendarId,
            TargetCalendarName = connection.TargetCalendarName,
        };
    }

    private static List<string> Sorted(IReadOnlySet<string> scopes) => [.. scopes.Order(StringComparer.Ordinal)];
}
