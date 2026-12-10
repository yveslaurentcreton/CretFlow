using CretFlow.Api.Attention;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// The attention items of connections, raised and resolved in the unit of work of the change they record, so that an
// item changes in the same save as the connection's state. Nothing here saves.
internal sealed class ConnectionAttention(AttentionItems items)
{
    // REQ-005: a Google project in Testing ends its authorizations after seven days.
    private const int TestingFromDay = 6;
    private const int TestingToDay = 8;

    private readonly AttentionItems _items = items;

    // The connection was just set aside; failure is what the refresh learned, if a refresh set it aside.
    public Task<bool> NeedsReauthorizationAsync(Connection connection, RefreshFailure? failure, DateTime now, CancellationToken cancellationToken)
    {
        var details = new AttentionDetails
        {
            Reason = ConnectionApiValues.Of(connection.Reason),
            ProviderCode = connection.ProviderCode,
            OAuthError = failure?.OAuthError,
            ErrorCodes = failure?.ErrorCodes is { Count: > 0 } codes ? codes : null,
            Stage = failure?.OAuthError is null ? null : ConnectionApiValues.Of(ProviderErrorStage.Refresh),
            Scope = failure?.Scope,
            TestingHint = IsProbablyInTesting(connection, failure, now) ? true : null,
            Action = IsSecretProblem(connection, failure) ? AttentionActions.UpdateSecret : AttentionActions.Reauthorize,
        };
        return _items.RaiseAsync(AttentionKinds.ConnectionReauthorizationRequired, Subject(connection), details, now, cancellationToken);
    }

    // The connection still needs re-authorization: its item was last seen now.
    public Task<bool> StillNeedsReauthorizationAsync(Connection connection, DateTime now, CancellationToken cancellationToken) =>
        _items.SeeAgainAsync(AttentionKinds.ConnectionReauthorizationRequired, Subject(connection), now, cancellationToken);

    public Task<bool> ConnectedAsync(Connection connection, DateTime now, CancellationToken cancellationToken) =>
        _items.ResolveAsync(AttentionKinds.ConnectionReauthorizationRequired, Subject(connection), now, cancellationToken);

    // REQ-012: from 30 days before the secret's expiry date until a later date or none is entered. True when it opened
    // or resolved the item.
    public Task<bool> CheckSecretAsync(Connection connection, DateTime now, CancellationToken cancellationToken)
    {
        if (connection.SecretWarningOn(DateOnly.FromDateTime(now)) is not { } warning)
        {
            return _items.ResolveAsync(AttentionKinds.ConnectionSecretExpiresSoon, Subject(connection), now, cancellationToken);
        }

        var details = new AttentionDetails
        {
            Reason = ConnectionApiValues.Of(warning),
            SecretExpiresOn = connection.SecretExpiresOn,
            Action = AttentionActions.UpdateSecret,
        };
        return _items.RaiseAsync(AttentionKinds.ConnectionSecretExpiresSoon, Subject(connection), details, now, cancellationToken);
    }

    public Task RemovedAsync(Connection connection, DateTime now, CancellationToken cancellationToken) =>
        _items.ResolveAllAsync(Subject(connection), now, cancellationToken);

    private static AttentionSubject Subject(Connection connection) => AttentionSubject.Connection(connection.Id);

    // Google's invalid_grant six to eight days (counted in whole days, inclusive) after the consent.
    private static bool IsProbablyInTesting(Connection connection, RefreshFailure? failure, DateTime now) =>
        connection is { Provider: ProviderKeys.Google, Reason: ReauthorizationReason.GrantRejected, ConsentedAt: { } consentedAt }
        && failure?.OAuthError == "invalid_grant"
        && (int)Math.Floor((now - consentedAt).TotalDays) is >= TestingFromDay and <= TestingToDay;

    // A rejected client whose secret is the problem is resolved by a new secret; any other rejection needs a
    // re-authorization with corrected app details. Microsoft names a wrong or expired secret by its AADSTS number; Google
    // answers invalid_client for a wrong secret (and for an unknown client id, which the owner sees on the same page).
    private static bool IsSecretProblem(Connection connection, RefreshFailure? failure) =>
        connection is { Reason: ReauthorizationReason.ClientRejected, ClientSecret: not null }
        && (connection.Provider == ProviderKeys.Google
            ? failure?.OAuthError == "invalid_client"
            : connection.ProviderCode is "AADSTS7000215" or "AADSTS7000222");
}

// Describes the items about connections for the list: the connection's label and the catalogue's explanation of the
// provider's code at the stage it was refused.
internal sealed class ConnectionAttentionSubjects(IConnectionRepository connections, AuthorizationProfiles profiles) : IAttentionSubjects
{
    private readonly IConnectionRepository _connections = connections;
    private readonly AuthorizationProfiles _profiles = profiles;

    public string SubjectKind => AttentionSubjectKinds.Connection;

    public async Task<IReadOnlyDictionary<Guid, AttentionItemDescription>> DescribeAsync(IReadOnlyList<AttentionItem> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return new Dictionary<Guid, AttentionItemDescription>();
        }

        var byId = (await _connections.ListAsync(cancellationToken)).ToDictionary(connection => connection.Id);
        return items.ToDictionary(item => item.Id, item => Describe(item, byId.GetValueOrDefault(item.SubjectId)));
    }

    private AttentionItemDescription Describe(AttentionItem item, Connection? connection)
    {
        var details = item.Details;
        var stage = ConnectionApiValues.Parse<ProviderErrorStage>(details.Stage);
        if (connection is null || details.OAuthError is not { } error || stage is not { } errorStage || _profiles.Find(connection.Provider) is not { } profile)
        {
            return new AttentionItemDescription(connection?.Label, Explanation: null, ExplanationAction: null, GuideSection: null);
        }

        var explanation = profile.ExplainError(new ProviderError(error, Description: null, details.ErrorCodes ?? []), errorStage);
        return new AttentionItemDescription(connection.Label, explanation.Explanation, explanation.Action, explanation.GuideSection);
    }
}
