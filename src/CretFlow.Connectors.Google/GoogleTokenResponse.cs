using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Google;

// Reads Google's token response. Every calendar scope of the connection's access must be listed in scope, since the
// owner can untick it on the consent screen; openid is proven by the id_token, and email counts as granted when scope
// lists it (Google answers it as userinfo.email). A redemption always reports the granted scopes and the account and
// needs a refresh token; a refresh without scope keeps the granted scopes, and one with an id_token reports the
// account, so the shared client checks that the account did not change. refresh_token_expires_in, which Google sends
// for time-based access, is the grant's lifetime.
internal static class GoogleTokenResponse
{
    public static TokenResponseReading Read(ProviderSettings settings, TokenResponseContext context)
    {
        var response = context.Response;
        var listed = Listed(response.Scope);
        var isRedemption = context.Kind is TokenResponseKind.Redemption;
        if (isRedemption || listed is not null)
        {
            var missing = context.RequestedScopes.Where(GoogleScopes.IsCalendarScope).FirstOrDefault(scope => listed?.Contains(scope) != true);
            if (missing is not null)
            {
                return new TokenResponseReading.PermissionMissing(GoogleScopes.ShortName(missing));
            }
        }

        if (isRedemption && string.IsNullOrEmpty(response.RefreshToken))
        {
            return new TokenResponseReading.RefreshTokenMissing();
        }

        if (isRedemption && string.IsNullOrEmpty(response.IdToken))
        {
            return new TokenResponseReading.PermissionMissing(GoogleScopes.OpenId);
        }

        AuthorizedAccount? account = null;
        if (!string.IsNullOrEmpty(response.IdToken))
        {
            switch (GoogleIdToken.Read(response.IdToken, settings))
            {
                case AccountReading.Rejected rejected:
                    return new TokenResponseReading.AccountRejected(rejected.Detail);
                case AccountReading.Read read:
                    account = read.Account;
                    break;
            }
        }

        var grantedScopes = listed is null ? null : Granted(context.RequestedScopes, listed);
        return new TokenResponseReading.Accepted(grantedScopes, account, response.RefreshTokenExpiresIn);
    }

    // Null when the response has no scope at all.
    private static HashSet<string>? Listed(string? scope) =>
        scope is null ? null : new HashSet<string>(scope.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    // The calendar scopes were checked above; openid was checked on a redemption, and a refresh is only possible while
    // it holds.
    private static FrozenSet<string> Granted(IReadOnlyList<string> requestedScopes, HashSet<string> listed) =>
        requestedScopes
            .Where(scope => scope switch
            {
                GoogleScopes.OpenId => true,
                GoogleScopes.Email => listed.Contains(GoogleScopes.Email) || listed.Contains(GoogleScopes.UserInfoEmail),
                _ => listed.Contains(scope),
            })
            .ToFrozenSet(StringComparer.Ordinal);
}
