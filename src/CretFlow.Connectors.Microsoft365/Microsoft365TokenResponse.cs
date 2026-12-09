using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Microsoft365;

// Reads Microsoft's token response. The granted scopes come back in the form they were requested: Microsoft names a
// Graph permission with or without its resource address and in any case, and leaving out scope means "the scopes
// requested". offline_access is proven by a refresh token and openid by an id_token, since Microsoft need not list
// them. A redemption always reports the granted scopes and the account; a refresh reports the account whenever it
// carries an id_token, so the shared client checks that the account did not change.
internal static class Microsoft365TokenResponse
{
    public static TokenResponseReading Read(ProviderSettings settings, TokenResponseContext context)
    {
        var response = context.Response;
        var listed = Listed(response.Scope);
        var calendarScope = context.RequestedScopes.FirstOrDefault(Microsoft365Scopes.IsCalendarScope) ?? Microsoft365Scopes.CalendarsReadBasic;
        if (!IsGranted(calendarScope, listed))
        {
            return new TokenResponseReading.PermissionMissing(Microsoft365Scopes.ShortName(calendarScope));
        }

        var isRedemption = context.Kind is TokenResponseKind.Redemption;
        if (isRedemption && string.IsNullOrEmpty(response.RefreshToken))
        {
            return new TokenResponseReading.PermissionMissing(Microsoft365Scopes.OfflineAccess);
        }

        if (isRedemption && string.IsNullOrEmpty(response.IdToken))
        {
            return new TokenResponseReading.PermissionMissing(Microsoft365Scopes.OpenId);
        }

        AuthorizedAccount? account = null;
        if (!string.IsNullOrEmpty(response.IdToken))
        {
            switch (Microsoft365IdToken.Read(response.IdToken, settings))
            {
                case AccountReading.Rejected rejected:
                    return new TokenResponseReading.AccountRejected(rejected.Detail);
                case AccountReading.Read read:
                    account = read.Account;
                    break;
            }
        }

        // On a refresh without scope the granted scopes stay as they are; a redemption always reports them.
        var grantedScopes = !isRedemption && listed is null ? null : Granted(context.RequestedScopes, listed);
        return new TokenResponseReading.Accepted(grantedScopes, account, GrantLifetime: null);
    }

    // Null when the response has no scope at all.
    private static string[]? Listed(string? scope) => scope?.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsGranted(string requestedScope, string[]? listed) =>
        listed is null || listed.Any(scope => Microsoft365Scopes.AreSame(scope, requestedScope));

    // offline_access and openid were checked above on a redemption, and a refresh is only possible while both hold.
    private static FrozenSet<string> Granted(IReadOnlyList<string> requestedScopes, string[]? listed) =>
        requestedScopes
            .Where(scope => scope is Microsoft365Scopes.OfflineAccess or Microsoft365Scopes.OpenId || IsGranted(scope, listed))
            .ToFrozenSet(StringComparer.Ordinal);
}
