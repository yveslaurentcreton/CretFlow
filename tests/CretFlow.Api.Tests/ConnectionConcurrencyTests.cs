using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// The writers of a connection other than the OAuth client, when another writer saved the connection between their
// read and their save: the connection's version tells, and none of them answers 500. Renaming, removing and the
// stored-credentials check try once more on fresh data; replacing the secret answers 409, because the secret was meant
// for the app details the owner saw.
public sealed class ConnectionConcurrencyTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly Interference _interference = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Rename_ConnectionSavedByAnotherWriterOnce_IsRenamedOnFreshData()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        _interference.Remaining = 1;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{connectionId}", new { label = "Fabrikam" });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal("Fabrikam", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("label").GetString());
    }

    [Fact]
    public async Task Rename_ConnectionSavedByAnotherWriterTwice_AnswersConflictAndKeepsTheLabel()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        _interference.Remaining = 2;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{connectionId}", new { label = "Fabrikam" });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("Contoso", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("label").GetString());
    }

    [Fact]
    public async Task ReplaceSecret_ConnectionSavedByAnotherWriter_AnswersConflictAndKeepsTheSecret()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        var before = ConnectionSeed.StoredValues(_directory, "Contoso");
        _interference.Remaining = 1;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = "synthetic-client-secret-9", secretExpiresOn = "2028-01-31" });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal(before, ConnectionSeed.StoredValues(_directory, "Contoso"));
    }

    [Fact]
    public async Task Remove_ConnectionSavedByAnotherWriterOnceOrTwice_IsRemovedOnFreshDataOrAnswersConflict()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var contosoId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        var fabrikamId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Fabrikam", clientId: "client-2"));

        // Act
        _interference.Remaining = 1;
        var removedOnRetry = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{contosoId}");
        _interference.Remaining = 2;
        var conflict = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{fabrikamId}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, removedOnRetry);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{contosoId}"));
        Assert.Equal(HttpStatusCode.Conflict, conflict);
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{fabrikamId}"));
    }

    [Fact]
    public async Task CheckStoredCredentials_ConnectionSavedByAnotherWriterOnce_ChecksAgainOnFreshData()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionSeed.ConnectedAsync(application, "Contoso", "synthetic-refresh-token-1", "synthetic-client-secret-1", ReauthorizationReason.KeysMissing);
        _interference.Remaining = 1;

        // Act
        await using (var scope = application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CheckStoredCredentials>().ExecuteAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new InterferedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _interference, _directory)));

    private sealed class Interference
    {
        public int Remaining { get; set; }
    }

    // Before each of the next saves, another writer saves every connection, as a refresh or a re-authorization would.
    private sealed class InterferedUnitOfWork(IUnitOfWork database, Interference interference, TestDirectory directory) : IUnitOfWork
    {
        private readonly IUnitOfWork _database = database;
        private readonly Interference _interference = interference;
        private readonly TestDirectory _directory = directory;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (_interference.Remaining > 0)
            {
                _interference.Remaining--;
                using var connection = SqliteFile.Open(_directory.DatabasePath);
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE Connections SET Version = Version + 1";
                command.ExecuteNonQuery();
            }

            return _database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => _database.DiscardChanges();
    }
}
