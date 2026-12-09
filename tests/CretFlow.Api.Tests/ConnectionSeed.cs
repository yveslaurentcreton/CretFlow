using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// Authorized connections, stored as the OAuth client of S-010 will store them: through the entity, with the
// application's own credential protector. The values are plainly synthetic.
internal static class ConnectionSeed
{
    public const string TenantId = "00000000-0000-0000-0000-000000000001";
    public const string AccountName = "alex@example.com";

    public static readonly DateTime ConsentedAt = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    public static async Task<Guid> ConnectedAsync(
        CretFlowApplication application,
        string label,
        string refreshToken,
        string? clientSecret,
        ReauthorizationReason? reauthorizationReason = null,
        string provider = ProviderKeys.Microsoft365,
        DateOnly? secretExpiresOn = null)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
        var settings = provider == ProviderKeys.Google
            ? new ProviderSettings
            {
                ClientId = $"client-of-{label.ToLowerInvariant()}",
                CalendarAccess = CalendarAccess.Created,
                RedirectChoice = RedirectChoice.Localhost,
            }
            : new ProviderSettings
            {
                ClientId = $"client-of-{label.ToLowerInvariant()}",
                TenantId = TenantId,
                Shape = clientSecret is null ? RegistrationShape.Public : RegistrationShape.Web,
                RedirectChoice = clientSecret is null ? RedirectChoice.Localhost : RedirectChoice.Public,
            };
        var secret = clientSecret is null ? (ProtectedCredential?)null : protector.Protect(CredentialKind.ClientSecret, clientSecret);
        var connection = Connection.Create(
            Guid.NewGuid(),
            provider,
            label,
            new ConnectionAppDetails(settings, secret, secretExpiresOn),
            [SyntheticAuthorizationProfile.RequiredScope]);
        var completion = connection.CompleteAuthorization(
            new AuthorizationGrant
            {
                Account = new AuthorizedAccount($"synthetic-account-of-{label.ToLowerInvariant()}", AccountName),
                RefreshToken = protector.Protect(CredentialKind.RefreshToken, refreshToken),
                GrantedScopes = new HashSet<string> { SyntheticAuthorizationProfile.RequiredScope },
            },
            ConsentedAt);
        Assert.IsType<AuthorizationCompletion.Completed>(completion);
        if (reauthorizationReason is { } reason)
        {
            Assert.IsType<ConnectionChange.Applied>(connection.RequireReauthorization(reason, "synthetic-provider-code"));
        }

        scope.ServiceProvider.GetRequiredService<IConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    public static string Unprotect(CretFlowApplication application, CredentialKind kind, string protectedValue)
    {
        var protector = application.Services.GetRequiredService<ICredentialProtector>();
        var unprotected = Assert.IsType<CredentialUnprotection.Unprotected>(protector.Unprotect(kind, new ProtectedCredential(protectedValue)));
        return unprotected.Value;
    }

    // The protected values as they are stored, read straight from the database file.
    public static (string? RefreshToken, string? ClientSecret) StoredValues(TestDirectory directory, string label)
    {
        using var connection = SqliteFile.Open(directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT RefreshToken, ClientSecret FROM Connections WHERE Label = $label";
        command.Parameters.AddWithValue("$label", label);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read(), $"No connection {label} is stored.");
        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }
}
