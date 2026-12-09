namespace CretFlow.Api.Connections;

// The second door to CompleteAuthorization (S-014): the owner pastes the address the provider's redirect landed on.
// The address is compared with the redirect URI of the authorization this browser started for this connection before
// its state is looked up, so an address that does not belong to it tells nothing about any state. Everything that
// protects the redirect endpoint (session, binding cookie, single use, expiry, the connection of the state) holds,
// because the completion itself is CompleteAuthorization's.
internal sealed partial class CompletePastedAuthorization(
    IPendingAuthorizationRepository pendingAuthorizations,
    CompleteAuthorization completeAuthorization,
    GetAuthorization getAuthorization,
    ILogger<CompletePastedAuthorization> logger)
{
    private readonly IPendingAuthorizationRepository _pendingAuthorizations = pendingAuthorizations;
    private readonly CompleteAuthorization _completeAuthorization = completeAuthorization;
    private readonly GetAuthorization _getAuthorization = getAuthorization;
    private readonly ILogger<CompletePastedAuthorization> _logger = logger;

    public async Task<CompletePastedAuthorizationOutcome> ExecuteAsync(Guid connectionId, string address, string? browserBinding, CancellationToken cancellationToken)
    {
        if (PastedAddress.Parse(address) is not { } pasted)
        {
            return AddressRefused(connectionId, PastedAddressProblem.NotAnAddress);
        }

        var started = browserBinding is null ? null : await _pendingAuthorizations.FindStartedByBrowserAsync(connectionId, browserBinding, cancellationToken);
        if (started is null)
        {
            LogNoAuthorizationOfThisBrowser(_logger, connectionId);
            return new CompletePastedAuthorizationOutcome.NoLongerValid(AuthorizationAnswerRefusal.Unknown);
        }

        if (!PastedAddress.IsAddressOf(pasted, new Uri(started.RedirectUri)))
        {
            return AddressRefused(connectionId, PastedAddressProblem.OtherAddress);
        }

        if (PastedAddress.ReadAnswer(pasted) is not { } answer)
        {
            return AddressRefused(connectionId, PastedAddressProblem.NoResult);
        }

        if (answer.State is null)
        {
            LogWithoutState(_logger, connectionId);
            return new CompletePastedAuthorizationOutcome.NoLongerValid(AuthorizationAnswerRefusal.Unknown);
        }

        var outcome = await _completeAuthorization.ExecuteAsync(
            new AuthorizationAnswer
            {
                State = answer.State,
                BrowserBinding = browserBinding,
                Code = answer.Code,
                Error = answer.Error,
                ErrorDescription = answer.ErrorDescription,
                ConnectionId = connectionId,
            },
            cancellationToken);
        return outcome switch
        {
            CompleteAuthorizationOutcome.Completed completed => await AnsweredAsync(connectionId, completed.AuthorizationId, cancellationToken),
            CompleteAuthorizationOutcome.Failed failed => await AnsweredAsync(connectionId, failed.AuthorizationId, cancellationToken),
            CompleteAuthorizationOutcome.Refused { Refusal: AuthorizationAnswerRefusal.NoResult } => AddressRefused(connectionId, PastedAddressProblem.NoResult),
            CompleteAuthorizationOutcome.Refused refused => new CompletePastedAuthorizationOutcome.NoLongerValid(refused.Refusal),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private async Task<CompletePastedAuthorizationOutcome> AnsweredAsync(Guid connectionId, Guid authorizationId, CancellationToken cancellationToken)
    {
        var state = await _getAuthorization.ExecuteAsync(connectionId, authorizationId, cancellationToken);
        return state is null ? new CompletePastedAuthorizationOutcome.NotFound() : new CompletePastedAuthorizationOutcome.Answered(state);
    }

    private CompletePastedAuthorizationOutcome.AddressRefused AddressRefused(Guid connectionId, PastedAddressProblem problem)
    {
        LogAddressRefused(_logger, connectionId, problem);
        return new CompletePastedAuthorizationOutcome.AddressRefused(problem);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pasted address for connection {ConnectionId} was refused and nothing was looked up or redeemed: {Problem}")]
    private static partial void LogAddressRefused(ILogger logger, Guid connectionId, PastedAddressProblem problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pasted address for connection {ConnectionId} came from a browser that started no authorization of it; nothing was redeemed")]
    private static partial void LogNoAuthorizationOfThisBrowser(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pasted address for connection {ConnectionId} carries no state; nothing was looked up or redeemed")]
    private static partial void LogWithoutState(ILogger logger, Guid connectionId);
}

internal enum PastedAddressProblem
{
    // Not an absolute http or https URL.
    NotAnAddress,

    // Not the redirect URI the authorization was started with.
    OtherAddress,

    // Neither a code nor an error, or one of them given twice.
    NoResult,
}

internal abstract record CompletePastedAuthorizationOutcome
{
    private CompletePastedAuthorizationOutcome()
    {
    }

    // Completed or failed, as GetAuthorization reads it.
    public sealed record Answered(AuthorizationState State) : CompletePastedAuthorizationOutcome;

    public sealed record AddressRefused(PastedAddressProblem Problem) : CompletePastedAuthorizationOutcome;

    // No authorization of this connection and this browser matches, or it expired or was used: nothing was redeemed.
    public sealed record NoLongerValid(AuthorizationAnswerRefusal Refusal) : CompletePastedAuthorizationOutcome;

    // The connection was removed while the code was redeemed.
    public sealed record NotFound : CompletePastedAuthorizationOutcome;
}
