using CretFlow.Api.Data;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Connections;

internal static partial class AuthorizationRoutes
{
    public const string BrowserBindingCookieName = "CretFlow.Authorization";
    public static readonly string[] CallbackPaths = ["/oauth/callback", "/cretflow/oauth/callback"];

    public static IEndpointRouteBuilder MapAuthorizationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var connections = endpoints.MapConnectionsGroup();
        connections.MapPost("/{id:guid}/authorization", StartAsync);
        connections.MapGet("/{id:guid}/authorization/{authorizationId:guid}", GetAsync);
        connections.MapPost("/{id:guid}/authorization/complete", CompletePastedAsync);

        // Anonymous, because the provider sends the browser here; without the owner's session nothing is looked up. The
        // handler checks the instance lease itself, after the session.
        foreach (var path in CallbackPaths)
        {
            endpoints.MapGet(path, CallbackAsync).AllowAnonymous().WithMetadata(RequiresInstanceLease.ByHandler);
        }

        return endpoints;
    }

    private static async Task<Results<Ok<StartAuthorizationResponse>, ValidationProblem, NotFound, ProblemHttpResult>> StartAsync(
        Guid id,
        StartAuthorizationRequest request,
        IValidator<StartAuthorizationRequest> validator,
        StartAuthorization startAuthorization,
        IOptions<CretFlowOptions> options,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await startAuthorization.ExecuteAsync(id, request, cancellationToken);
        switch (outcome)
        {
            case StartAuthorizationOutcome.Started started:
                SetBrowserBinding(context.Response, started.Authorization.BrowserBinding, options.Value);
                return TypedResults.Ok(new StartAuthorizationResponse(
                    started.Authorization.AuthorizationId,
                    started.Authorization.AuthorizationUrl.AbsoluteUri,
                    started.Authorization.RedirectUri.AbsoluteUri,
                    ConnectionApiValues.Of(started.Authorization.Completion),
                    started.Authorization.ExpiresAt));
            case StartAuthorizationOutcome.NotFound:
                return TypedResults.NotFound();
            case StartAuthorizationOutcome.Invalid refused:
                return TypedResults.ValidationProblem(refused.Errors);
            case StartAuthorizationOutcome.FullDetailInUse inUse:
                return TypedResults.Problem(
                    title: "Flows on this connection mirror with the detail level Full, which needs Calendars.Read. Change them first.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?>
                    {
                        ["reason"] = "fullDetailInUse",
                        ["flows"] = inUse.Flows.Select(flow => new { id = flow.Id, name = flow.Name }).ToList(),
                    });
            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    private static async Task<Results<Ok<GetAuthorizationResponse>, NotFound>> GetAsync(
        Guid id,
        Guid authorizationId,
        GetAuthorization getAuthorization,
        CancellationToken cancellationToken)
    {
        var state = await getAuthorization.ExecuteAsync(id, authorizationId, cancellationToken);
        return state is null ? TypedResults.NotFound() : TypedResults.Ok(state.ToResponse());
    }

    private static async Task<Results<Ok<GetAuthorizationResponse>, ValidationProblem, NotFound, ProblemHttpResult>> CompletePastedAsync(
        Guid id,
        CompletePastedAuthorizationRequest request,
        IValidator<CompletePastedAuthorizationRequest> validator,
        CompletePastedAuthorization completePastedAuthorization,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await completePastedAuthorization.ExecuteAsync(id, request.Address!, context.Request.Cookies[BrowserBindingCookieName], cancellationToken);
        return outcome switch
        {
            CompletePastedAuthorizationOutcome.Answered answered => TypedResults.Ok(answered.State.ToResponse()),
            CompletePastedAuthorizationOutcome.AddressRefused refused => AddressProblem(refused.Problem),
            CompletePastedAuthorizationOutcome.NoLongerValid noLongerValid => NoLongerValidProblem(noLongerValid.Refusal),
            CompletePastedAuthorizationOutcome.NotFound => TypedResults.NotFound(),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    // The detail says what was expected; nothing of the pasted address is repeated.
    private static ProblemHttpResult AddressProblem(PastedAddressProblem problem)
    {
        var (reason, detail) = problem switch
        {
            PastedAddressProblem.NotAnAddress => ("notAnAddress", "Paste the whole address from the browser's address bar, starting with http:// or https://."),
            PastedAddressProblem.OtherAddress => ("otherAddress", "This is not the address CretFlow sent you to."),
            PastedAddressProblem.NoResult => ("noResult", "The address has no sign-in result; copy it again after the page has failed to load."),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
        return TypedResults.Problem(
            title: "The pasted address was not accepted.",
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["reason"] = reason });
    }

    private static ProblemHttpResult NoLongerValidProblem(AuthorizationAnswerRefusal refusal)
    {
        var (reason, detail) = refusal is AuthorizationAnswerRefusal.AlreadyUsed
            ? ("alreadyUsed", "This sign-in was already used; start again.")
            : ("noLongerValid", "This sign-in is no longer valid; start again.");
        return TypedResults.Problem(
            title: "The sign-in cannot be completed.",
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = reason });
    }

    private static async Task<RedirectHttpResult> CallbackAsync(
        HttpContext context,
        CompleteAuthorization completeAuthorization,
        IOptions<CretFlowOptions> options,
        InstanceLeaseHolder lease,
        ILogger<CompleteAuthorization> logger,
        CancellationToken cancellationToken)
    {
        var publicUrl = options.Value.PublicUri();
        if (context.User.Identity?.IsAuthenticated != true)
        {
            LogWithoutSession(logger);
            return TypedResults.Redirect(publicUrl.AbsoluteUri);
        }

        // The authorization stays pending; the owner completes it on the active instance or starts again there.
        if (!await InstanceLeaseGate.IsActiveAsync(lease, cancellationToken))
        {
            LogInstanceNotActive(logger);
            return TypedResults.Redirect(Invalid(publicUrl));
        }

        var query = context.Request.Query;
        if (Single(query["state"]) is not { } state)
        {
            LogWithoutState(logger);
            return TypedResults.Redirect(Invalid(publicUrl));
        }

        var outcome = await completeAuthorization.ExecuteAsync(
            new AuthorizationAnswer
            {
                State = state,
                BrowserBinding = context.Request.Cookies[BrowserBindingCookieName],
                Code = Single(query["code"]),
                Error = Single(query["error"]),
                ErrorDescription = Single(query["error_description"]),
            },
            cancellationToken);
        return outcome switch
        {
            CompleteAuthorizationOutcome.Completed completed => TypedResults.Redirect(ConnectionPage(publicUrl, completed.ConnectionId, completed.AuthorizationId)),
            CompleteAuthorizationOutcome.Failed failed => TypedResults.Redirect(ConnectionPage(publicUrl, failed.ConnectionId, failed.AuthorizationId)),
            CompleteAuthorizationOutcome.Refused => TypedResults.Redirect(Invalid(publicUrl)),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    // A parameter given twice is not taken: the answer is not the one the provider sent.
    private static string? Single(Microsoft.Extensions.Primitives.StringValues values) => values.Count == 1 && !string.IsNullOrEmpty(values[0]) ? values[0] : null;

    private static string Invalid(Uri publicUrl) => new Uri(publicUrl, "connections?authorization=invalid").AbsoluteUri;

    private static string ConnectionPage(Uri publicUrl, Guid connectionId, Guid authorizationId) =>
        new Uri(publicUrl, $"connections/{connectionId}?authorization={authorizationId}").AbsoluteUri;

    // Binds the authorization to this browser: a redirect is accepted only with this cookie (REQ-054).
    private static void SetBrowserBinding(HttpResponse response, string browserBinding, CretFlowOptions options) =>
        response.Cookies.Append(BrowserBindingCookieName, browserBinding, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = options.IsHttps(),
            Path = options.PublicUri().AbsolutePath,
            MaxAge = PendingAuthorization.Lifetime,
            IsEssential = true,
        });

    private static GetAuthorizationResponse ToResponse(this AuthorizationState state)
    {
        return new GetAuthorizationResponse
        {
            AuthorizationId = state.AuthorizationId,
            ConnectionId = state.ConnectionId,
            Status = ConnectionApiValues.Of(state.Status),
            ExpiresAt = state.ExpiresAt,
            Reason = state.Failure is null ? null : ConnectionApiValues.Of(state.Failure.Reason),
            ProviderCode = state.Failure?.ProviderCode,
            ProviderError = state.Failure?.OAuthError,
            Description = state.Failure?.Description,
            Explanation = state.Failure?.Explanation,
            Action = state.Failure?.Action,
            GuideSection = state.Failure?.GuideSection,
            Detail = state.Failure?.Detail,
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The OAuth redirect was called without the owner's session; nothing was looked up or redeemed")]
    private static partial void LogWithoutSession(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The OAuth redirect reached an instance that does not hold the instance lease; nothing was looked up or redeemed")]
    private static partial void LogInstanceNotActive(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The OAuth redirect was called without a state; nothing was looked up or redeemed")]
    private static partial void LogWithoutState(ILogger logger);
}

internal sealed record StartAuthorizationResponse(Guid AuthorizationId, string AuthorizationUrl, string RedirectUri, string Completion, DateTime ExpiresAt);

// Reason and the fields after it are set for a failed authorization only.
internal sealed class GetAuthorizationResponse
{
    public required Guid AuthorizationId { get; init; }

    public required Guid ConnectionId { get; init; }

    public required string Status { get; init; }

    public required DateTime ExpiresAt { get; init; }

    public required string? Reason { get; init; }

    public required string? ProviderCode { get; init; }

    public required string? ProviderError { get; init; }

    public required string? Description { get; init; }

    public required string? Explanation { get; init; }

    public required string? Action { get; init; }

    public required string? GuideSection { get; init; }

    public required string? Detail { get; init; }
}
