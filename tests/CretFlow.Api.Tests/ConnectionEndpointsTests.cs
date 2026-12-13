using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CretFlow.Api.Tests;

public sealed class ConnectionEndpointsTests : IDisposable
{
    private const string SyntheticSecret = "synthetic-client-secret-1";
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string ClientId = "00000000-0000-0000-0000-00000000000A";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Create_MicrosoftWebWithSecret_AnswersCreatedWithThePendingConnection()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", MicrosoftWeb("  Contoso  "));

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var connection = await ReadAsync(response);
        Assert.Equal($"/api/connections/{connection.GetProperty("id").GetGuid()}", response.Headers.Location?.OriginalString);
        Assert.Equal("Contoso", connection.GetProperty("label").GetString());
        Assert.Equal("microsoft365", connection.GetProperty("provider").GetString());
        Assert.Equal("pending", connection.GetProperty("state").GetString());
        Assert.True(connection.GetProperty("secretSet").GetBoolean());
        Assert.Equal("2027-06-30", connection.GetProperty("secretExpiresOn").GetString());
        var settings = connection.GetProperty("providerSettings");
        Assert.Equal(ClientId.ToLowerInvariant(), settings.GetProperty("clientId").GetString());
        Assert.Equal(TenantId, settings.GetProperty("tenantId").GetString());
        Assert.Equal("web", settings.GetProperty("shape").GetString());
        Assert.Equal("public", settings.GetProperty("redirectChoice").GetString());
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("calendarAccess").ValueKind);
        Assert.Equal([SyntheticAuthorizationProfile.RequiredScope], Strings(connection.GetProperty("requiredScopes")));
        Assert.Empty(Strings(connection.GetProperty("grantedScopes")));
        Assert.Equal(JsonValueKind.Null, connection.GetProperty("accountName").ValueKind);
        Assert.False(connection.TryGetProperty("secret", out _));
    }

    [Fact]
    public async Task List_TwoConnections_AnswersBothByLabelWithoutSecretsOrTokens()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        await CreateAsync(browser, Google("Fabrikam"));
        await ConnectionSeed.ConnectedAsync(application, "Contoso", "synthetic-refresh-token-1", "synthetic-client-secret-2");

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var connections = (await ReadAsync(response)).GetProperty("connections").EnumerateArray().ToList();
        Assert.Equal(["Contoso", "Fabrikam"], connections.Select(connection => connection.GetProperty("label").GetString()));
        var contoso = connections[0];
        Assert.Equal("connected", contoso.GetProperty("state").GetString());
        Assert.Equal(ConnectionSeed.AccountName, contoso.GetProperty("accountName").GetString());
        Assert.Equal([SyntheticAuthorizationProfile.RequiredScope], Strings(contoso.GetProperty("grantedScopes")));
        Assert.Equal("2026-12-09T10:00:00Z", contoso.GetProperty("consentedAt").GetString());
        var fabrikam = connections[1];
        Assert.Equal("google", fabrikam.GetProperty("provider").GetString());
        Assert.Equal("created", fabrikam.GetProperty("providerSettings").GetProperty("calendarAccess").GetString());
        Assert.Equal(JsonValueKind.Null, fabrikam.GetProperty("secretExpiresOn").ValueKind);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("synthetic-", body, StringComparison.Ordinal);
        Assert.DoesNotContain("refreshToken", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_ExistingAndUnknownId_AnswersTheConnectionOrNotFound()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await CreateAsync(browser, MicrosoftWeb("Contoso"));

        // Act
        using var existing = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{id}");
        using var unknown = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{Guid.NewGuid()}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        Assert.Equal(id, (await ReadAsync(existing)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Create_ClientIdTheProfileRefuses_AnswersBadRequestNamingTheField()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var request = MicrosoftWeb("Contoso", clientId: SyntheticAuthorizationProfile.RefusedClientId);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", request);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await ReadAsync(response)).GetProperty("errors");
        Assert.Equal(SyntheticAuthorizationProfile.RefusalMessage, errors.GetProperty("providerSettings.clientId")[0].GetString());
        Assert.Empty(await ListAsync(browser));
    }

    [Fact]
    public async Task Create_ShapeErrors_AnswersBadRequestNamingEachField()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var request = new
        {
            label = " ",
            provider = "microsoft365",
            providerSettings = new { clientId = ClientId, shape = "spa", calendarAccess = "owned", redirectChoice = "public" },
            secret = SyntheticSecret,
        };

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", request);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await ReadAsync(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("label", out _));
        Assert.True(errors.TryGetProperty("providerSettings.tenantId", out _));
        Assert.Equal("Choose web or public.", errors.GetProperty("providerSettings.shape")[0].GetString());
        Assert.True(errors.TryGetProperty("providerSettings.calendarAccess", out _));
    }

    [Fact]
    public async Task Create_UnknownProvider_AnswersBadRequestNamingTheProvider()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var request = new { label = "Contoso", provider = "northwind", providerSettings = new { clientId = ClientId, redirectChoice = "public" } };

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", request);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await ReadAsync(response)).GetProperty("errors").TryGetProperty("provider", out _));
    }

    [Fact]
    public async Task Create_ProviderWithoutARegisteredProfile_AnswersBadRequestAndStoresNothing()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithServices(services =>
            {
                services.RemoveAll<IAuthorizationProfile>();
                services.AddSingleton<IAuthorizationProfile>(new SyntheticAuthorizationProfile(ProviderKeys.Google));
            });
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", MicrosoftWeb("Contoso"));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await ReadAsync(response)).GetProperty("errors").TryGetProperty("provider", out _));
        Assert.Empty(await ListAsync(browser));
    }

    [Theory]
    [InlineData("public", true, false, "secret")]
    [InlineData("public", false, true, "secretExpiresOn")]
    [InlineData("web", false, false, "secret")]
    public async Task Create_SecretThatDoesNotFitTheShape_AnswersBadRequestNamingTheField(string shape, bool withSecret, bool withExpiry, string field)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var request = new
        {
            label = "Contoso",
            provider = "microsoft365",
            providerSettings = new { clientId = ClientId, tenantId = TenantId, shape, redirectChoice = "localhost" },
            secret = withSecret ? SyntheticSecret : null,
            secretExpiresOn = withExpiry ? "2027-06-30" : null,
        };

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", request);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await ReadAsync(response)).GetProperty("errors").TryGetProperty(field, out _));
        Assert.Empty(await ListAsync(browser));
    }

    [Fact]
    public async Task Create_LabelThatExistsInAnotherCase_AnswersConflictNamingTheExistingConnection()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var existingId = await CreateAsync(browser, MicrosoftWeb("Contoso"));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", Google(" CONTOSO "));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal(existingId, problem.GetProperty("existingConnectionId").GetGuid());
        Assert.Equal("Contoso", problem.GetProperty("existingConnectionLabel").GetString());
        Assert.Single(await ListAsync(browser));
    }

    [Fact]
    public async Task Rename_NewLabel_AnswersNoContentAndKeepsEverythingElse()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await CreateAsync(browser, MicrosoftWeb("Contoso"));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Patch, $"/api/connections/{id}", new { label = " Contoso calendar " });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var connection = Assert.Single(await ListAsync(browser));
        Assert.Equal("Contoso calendar", connection.GetProperty("label").GetString());
        Assert.Equal(ClientId.ToLowerInvariant(), connection.GetProperty("providerSettings").GetProperty("clientId").GetString());
    }

    [Fact]
    public async Task Rename_OnlyTheCaseOfItsOwnLabel_AnswersNoContent()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await CreateAsync(browser, MicrosoftWeb("Contoso"));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{id}", new { label = "CONTOSO" });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal("CONTOSO", Assert.Single(await ListAsync(browser)).GetProperty("label").GetString());
    }

    [Fact]
    public async Task Rename_LabelOfAnotherConnectionOrUnknownId_AnswersConflictOrNotFound()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var contosoId = await CreateAsync(browser, MicrosoftWeb("Contoso"));
        var fabrikamId = await CreateAsync(browser, Google("Fabrikam"));

        // Act
        using var duplicate = await browser.SendAsync(HttpMethod.Patch, $"/api/connections/{fabrikamId}", new { label = "contoso" });
        var unknown = await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{Guid.NewGuid()}", new { label = "Northwind Traders" });
        var invalid = await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{fabrikamId}", new { label = new string('a', 101) });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(contosoId, (await ReadAsync(duplicate)).GetProperty("existingConnectionId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, unknown);
        Assert.Equal(HttpStatusCode.BadRequest, invalid);
        Assert.Equal(["Contoso", "Fabrikam"], (await ListAsync(browser)).Select(connection => connection.GetProperty("label").GetString()));
    }

    [Fact]
    public async Task ReplaceSecret_ConnectedMicrosoftWeb_StoresTheNewSecretAndKeepsTheState()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await ConnectionSeed.ConnectedAsync(application, "Contoso", "synthetic-refresh-token-1", "synthetic-client-secret-2");
        var before = ConnectionSeed.StoredValues(_directory, "Contoso");

        // Act
        var status = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{id}/secret", new { secret = " synthetic-client-secret-3 ", secretExpiresOn = "2028-01-31" });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var after = ConnectionSeed.StoredValues(_directory, "Contoso");
        Assert.Equal(before.RefreshToken, after.RefreshToken);
        Assert.Equal("synthetic-client-secret-3", ConnectionSeed.Unprotect(application, CredentialKind.ClientSecret, after.ClientSecret!));
        var connection = Assert.Single(await ListAsync(browser));
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal("2028-01-31", connection.GetProperty("secretExpiresOn").GetString());
    }

    [Fact]
    public async Task ReplaceSecret_MicrosoftPublic_AnswersBadRequestAndStoresNoSecret()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await ConnectionSeed.ConnectedAsync(application, "Contoso", "synthetic-refresh-token-1", clientSecret: null);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, $"/api/connections/{id}/secret", new { secret = SyntheticSecret });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await ReadAsync(response)).GetProperty("errors").TryGetProperty("secret", out _));
        Assert.Null(ConnectionSeed.StoredValues(_directory, "Contoso").ClientSecret);
    }

    [Fact]
    public async Task ReplaceSecret_EmptySecretOrUnknownId_AnswersBadRequestOrNotFound()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await CreateAsync(browser, MicrosoftWeb("Contoso"));

        // Act
        var empty = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{id}/secret", new { secret = "  " });
        var unknown = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{Guid.NewGuid()}/secret", new { secret = SyntheticSecret });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, empty);
        Assert.Equal(HttpStatusCode.NotFound, unknown);
    }

    [Fact]
    public async Task Remove_ConnectionWithCalendarAndPendingAuthorization_RemovesAllOfThem()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await CreateAsync(browser, Google("Fabrikam"));
        await AddCalendarAndPendingAuthorizationAsync(application, id);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{id}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Empty(await ListAsync(browser));
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM ConnectionCalendars"));
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations"));
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{id}"));
    }

    [Fact]
    public async Task Remove_ConnectionInUse_AnswersConflictAndKeepsIt()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithServices(services => services.AddSingleton<IConnectionUsage, EveryConnectionInUse>());
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await CreateAsync(browser, MicrosoftWeb("Contoso"));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{id}");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Single(await ListAsync(browser));
    }

    [Fact]
    public async Task SetupPath_UnderConnections_IsNotTakenForAnId()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, "/api/connections/setup/microsoft365");

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
    }

    internal static object MicrosoftWeb(string label, string clientId = ClientId, string secret = SyntheticSecret) => new
    {
        label,
        provider = "microsoft365",
        providerSettings = new { clientId, tenantId = TenantId, shape = "web", redirectChoice = "public" },
        secret,
        secretExpiresOn = "2027-06-30",
    };

    internal static object Google(string label, string secret = "synthetic-client-secret-4") => new
    {
        label,
        provider = "google",
        providerSettings = new { clientId = "client-1.apps.googleusercontent.com", calendarAccess = "created", redirectChoice = "localhost" },
        secret,
    };

    internal static async Task<Guid> CreateAsync(Browser browser, object request)
    {
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync(response)).GetProperty("id").GetGuid();
    }

    // The authorization starts now on the application's clock. A fixed date would age with the calendar: once it is
    // 24 hours old, the start of the cleanup of old authorizations deletes it, whenever that start gets a thread.
    internal static async Task AddCalendarAndPendingAuthorizationAsync(CretFlowApplication application, Guid connectionId, string pkceVerifier = "synthetic-pkce-verifier-1")
    {
        await using var scope = application.Services.CreateAsyncScope();
        var connection = await scope.ServiceProvider.GetRequiredService<IConnectionRepository>().FindAsync(connectionId, TestContext.Current.CancellationToken);
        Assert.NotNull(connection);
        Assert.IsType<ConnectionChange.Applied>(connection.RecordCreatedCalendar("calendar-1", "Fabrikam"));
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
        scope.ServiceProvider.GetRequiredService<IPendingAuthorizationRepository>().Add(PendingAuthorization.Start(
            new PendingAuthorizationStart
            {
                Id = Guid.NewGuid(),
                ConnectionId = connectionId,
                State = "synthetic-state-1",
                BrowserBinding = "synthetic-browser-binding-1",
                PkceVerifier = protector.Protect(CredentialKind.PkceVerifier, pkceVerifier),
                RedirectUri = new Uri("http://localhost/cretflow/oauth/callback"),
                RequestedScopes = [SyntheticAuthorizationProfile.RequiredScope],
            },
            scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<JsonElement>> ListAsync(Browser browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ReadAsync(response)).GetProperty("connections").EnumerateArray().ToList();
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    private static List<string?> Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()).ToList();

    // As the flows answer for a connection a flow uses.
    private sealed class EveryConnectionInUse : IConnectionUsage
    {
        public Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConnectionUser>>> ListUsersAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<ConnectionUser>>>(connectionIds.ToDictionary(id => id, IReadOnlyList<ConnectionUser> (_) => [new ConnectionUser(Guid.Empty, "Contoso mirror")]));

        public Task<ConnectionUser?> FindSourceReaderAsync(Guid connectionId, Guid? exceptFlowId, CancellationToken cancellationToken) =>
            Task.FromResult<ConnectionUser?>(new ConnectionUser(Guid.Empty, "Contoso mirror"));

        public Task<IReadOnlyList<ConnectionUser>> ListFullDetailReadersAsync(Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConnectionUser>>([]);
    }
}
