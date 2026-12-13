namespace CretFlow.Connectors.Authorization;

public interface IAccessTokenSource
{
    Task<AccessTokenResult> GetAccessTokenAsync(Guid connectionId, CancellationToken cancellationToken);

    // A token other than the one the provider refused (a 401 before its expiry): the refused token is dropped and the
    // connection refreshed, unless another caller holds a newer token already. A refresh that fails for good answers
    // ReauthorizationRequired, as GetAccessTokenAsync does.
    Task<AccessTokenResult> GetFreshAccessTokenAsync(Guid connectionId, string refusedAccessToken, CancellationToken cancellationToken);
}

public abstract record AccessTokenResult
{
    private AccessTokenResult()
    {
    }

    public sealed record Issued(string AccessToken, DateTimeOffset ExpiresAt) : AccessTokenResult
    {
        public override string ToString() => $"{nameof(Issued)} {{ {nameof(ExpiresAt)} = {ExpiresAt:O} }}";
    }

    public sealed record ReauthorizationRequired(ReauthorizationReason Reason) : AccessTokenResult;

    // A transient failure; the connection's state is unchanged and a later call may succeed.
    public sealed record TemporarilyUnavailable : AccessTokenResult;

    // No such connection, or one that was never authorized.
    public sealed record NotConnected : AccessTokenResult;
}

public enum ReauthorizationReason
{
    GrantRejected,
    ScopeMissing,
    KeysMissing,
    ClientRejected,
    PolicyBlocked,
}
