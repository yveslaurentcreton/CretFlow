using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// What the completion of S-010 relies on: one account per app registration, and the lookup by the redirect's state.
public sealed class ConnectionRepositoryTests : IDisposable
{
    private const string ClientId = "client-1";
    private const string AccountKey = "synthetic-account-1";
    private const string ClientSecret = "synthetic-client-secret-1";
    private const string SyntheticState = "synthetic-state-1";
    private const string SyntheticBinding = "synthetic-browser-binding-1";
    private const string Verifier = "synthetic-pkce-verifier-1";

    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task FindByAccountAsync_ConnectedAccount_FindsItsConnection()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var id = await SaveAsync(application, Connected("Contoso", ClientId, AccountKey));

        // Act
        await using var scope = application.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IConnectionRepository>();
        var found = await repository.FindByAccountAsync(ProviderKeys.Microsoft365, ClientId, AccountKey, TestContext.Current.CancellationToken);
        var otherClient = await repository.FindByAccountAsync(ProviderKeys.Microsoft365, "client-2", AccountKey, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(id, found?.Id);
        Assert.Null(otherClient);
    }

    [Fact]
    public async Task SaveChangesAsync_SecondConnectionForTheSameAccountAndClient_IsRefusedByTheDatabase()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        await SaveAsync(application, Connected("Contoso", ClientId, AccountKey));

        // Act
        var exception = await Record.ExceptionAsync(() => SaveAsync(application, Connected("Fabrikam", ClientId, AccountKey)));

        // Assert
        Assert.IsType<DbUpdateException>(exception);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Connections"));
    }

    [Fact]
    public async Task SaveChangesAsync_TwoPendingConnectionsOfOneClient_AreBothStored()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        await SaveAsync(application, Pending("Contoso", ClientId));
        await SaveAsync(application, Pending("Fabrikam", ClientId));

        // Assert
        Assert.Equal(2L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Connections"));
    }

    [Fact]
    public async Task FindByStateAsync_PlainState_FindsThePendingAuthorizationStoredByItsHash()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var connectionId = await SaveAsync(application, Pending("Contoso", ClientId));
        await using (var scope = application.Services.CreateAsyncScope())
        {
            var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
            var reconfiguration = new ConnectionReconfiguration(
                Settings("client-2"),
                new ReconfiguredSecret.New(protector.Protect(CredentialKind.ClientSecret, ClientSecret), new DateOnly(2027, 6, 30)),
                new HashSet<string> { SyntheticAuthorizationProfile.RequiredScope });
            scope.ServiceProvider.GetRequiredService<IPendingAuthorizationRepository>().Add(PendingAuthorization.Start(
                new PendingAuthorizationStart
                {
                    Id = Guid.NewGuid(),
                    ConnectionId = connectionId,
                    State = SyntheticState,
                    BrowserBinding = SyntheticBinding,
                    PkceVerifier = protector.Protect(CredentialKind.PkceVerifier, Verifier),
                    RedirectUri = new Uri("https://cretflow.contoso.example/oauth/callback"),
                    RequestedScopes = [SyntheticAuthorizationProfile.RequiredScope, "openid"],
                    Reconfiguration = reconfiguration,
                },
                Now));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        await using var readScope = application.Services.CreateAsyncScope();
        var repository = readScope.ServiceProvider.GetRequiredService<IPendingAuthorizationRepository>();
        var found = await repository.FindByStateAsync(SyntheticState, TestContext.Current.CancellationToken);
        var unknown = await repository.FindByStateAsync("synthetic-state-2", TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(found);
        Assert.Null(unknown);
        Assert.Equal(connectionId, found.ConnectionId);
        Assert.True(found.IsBoundTo(SyntheticBinding));
        Assert.Equal(["openid", SyntheticAuthorizationProfile.RequiredScope], found.RequestedScopes.Order(StringComparer.Ordinal));
        Assert.Equal(Verifier, ConnectionSeed.Unprotect(application, CredentialKind.PkceVerifier, found.PkceVerifier.Value));
        Assert.NotNull(found.Reconfiguration);
        Assert.Equal(Settings("client-2"), found.Reconfiguration.Settings);
        Assert.Equal(new DateOnly(2027, 6, 30), Assert.IsType<ReconfiguredSecret.New>(found.Reconfiguration.Secret).ExpiresOn);
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations WHERE StateHash = 'synthetic-state-1'"));
    }

    private static async Task<Guid> SaveAsync(CretFlowApplication application, Connection connection)
    {
        await using var scope = application.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    private static Connection Pending(string label, string clientId) => Connection.Create(
        Guid.NewGuid(),
        ProviderKeys.Microsoft365,
        label,
        new ConnectionAppDetails(Settings(clientId), ClientSecret: null, SecretExpiresOn: null),
        [SyntheticAuthorizationProfile.RequiredScope]);

    private static Connection Connected(string label, string clientId, string accountKey)
    {
        var connection = Pending(label, clientId);
        var completion = connection.CompleteAuthorization(
            new AuthorizationGrant
            {
                Account = new AuthorizedAccount(accountKey, "alex@example.com"),
                RefreshToken = new ProtectedCredential("protected-refresh-token-1"),
                GrantedScopes = new HashSet<string> { SyntheticAuthorizationProfile.RequiredScope },
            },
            Now);
        Assert.IsType<AuthorizationCompletion.Completed>(completion);
        return connection;
    }

    private static ProviderSettings Settings(string clientId) => new()
    {
        ClientId = clientId,
        TenantId = ConnectionSeed.TenantId,
        Shape = RegistrationShape.Public,
        RedirectChoice = RedirectChoice.Localhost,
    };
}
