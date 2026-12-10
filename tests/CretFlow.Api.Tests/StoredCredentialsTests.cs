using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The credentials at rest: what a copy of the database reveals, and what a start does with a key ring that cannot
// decrypt them (REQ-053).
public sealed class StoredCredentialsTests : IDisposable
{
    private const string ContosoRefreshToken = "synthetic-refresh-token-1";
    private const string FabrikamRefreshToken = "synthetic-refresh-token-2";
    private const string NorthwindRefreshToken = "synthetic-refresh-token-3";
    private const string ContosoSecret = "synthetic-client-secret-1";
    private const string FabrikamSecret = "synthetic-client-secret-2";

    private static readonly string[] Labels = ["Contoso", "Fabrikam", "Northwind Traders"];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task DatabaseWalAndBackup_KnownSyntheticCredentials_HoldNoneOfThem()
    {
        // Arrange
        string[] synthetic =
        [
            ContosoRefreshToken, FabrikamRefreshToken, ContosoSecret, FabrikamSecret,
            "synthetic-client-secret-3", "synthetic-client-secret-4", "synthetic-pkce-verifier-1",
        ];
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        await ConnectionSeed.ConnectedAsync(application, "Contoso", ContosoRefreshToken, ContosoSecret);
        await ConnectionSeed.ConnectedAsync(application, "Fabrikam", FabrikamRefreshToken, FabrikamSecret);
        var googleId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.Google("Northwind Traders", "synthetic-client-secret-3"));
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{googleId}/secret", new { secret = "synthetic-client-secret-4" }));
        await ConnectionEndpointsTests.AddCalendarAndPendingAuthorizationAsync(application, googleId, "synthetic-pkce-verifier-1");

        // Act
        using var backup = await browser.SendAsync(HttpMethod.Post, "/api/settings/backups");
        var backupFile = (await backup.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("fileName").GetString()!;
        var database = ReadShared(_directory.DatabasePath);
        var wal = ReadShared(_directory.DatabasePath + "-wal");
        var backupBytes = ReadShared(Path.Combine(_directory.BackupsDirectory, backupFile));

        // Assert
        Assert.Equal(HttpStatusCode.OK, backup.StatusCode);
        Assert.True(Contains([.. database, .. wal], "Northwind Traders"), "The search finds a label that is stored in plain text.");
        Assert.True(Contains(backupBytes, "Northwind Traders"), "The search finds a label in the backup.");
        foreach (var value in synthetic)
        {
            Assert.False(Contains(database, value), $"The database holds {value}.");
            Assert.False(Contains(wal, value), $"The -wal file holds {value}.");
            Assert.False(Contains(backupBytes, value), $"The backup holds {value}.");
        }
    }

    [Fact]
    public async Task Start_EmptyKeyRingDirectory_SetsConnectedConnectionsAsideForMissingKeysAndChangesNoStoredValue()
    {
        // Arrange
        await SeedThreeConnectionsAsync();
        var before = StoredValues();
        var originalKeys = MoveKeyRingAside();

        // Act
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        var connections = await SignInAndListAsync(application);
        using var client = application.CreateClient();
        using var ready = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(("reauthorizationRequired", "keysMissing"), connections["Contoso"]);
        Assert.Equal(("reauthorizationRequired", "keysMissing"), connections["Fabrikam"]);
        Assert.Equal(("reauthorizationRequired", "grantRejected"), connections["Northwind Traders"]);
        Assert.Equal(before, StoredValues());
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.True(Directory.Exists(originalKeys));
        Assert.Contains(application.Logs.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Message.Contains("needs re-authorization", StringComparison.Ordinal));
        var items = await OpenItemsAsync(application);
        Assert.Equal(["Contoso", "Fabrikam"], items.Select(item => item.GetProperty("subject").GetProperty("label").GetString()).Order(StringComparer.Ordinal));
        Assert.All(items, item =>
        {
            Assert.Equal("connection.reauthorizationRequired", item.GetProperty("kind").GetString());
            Assert.Equal("keysMissing", item.GetProperty("details").GetProperty("reason").GetString());
            Assert.Equal("reauthorize", item.GetProperty("action").GetProperty("kind").GetString());
        });
    }

    [Fact]
    public async Task Start_OriginalKeyRingAfterAStartWithoutIt_ConnectsThemAgainWithUnchangedValues()
    {
        // Arrange
        await SeedThreeConnectionsAsync();
        var before = StoredValues();
        var originalKeys = MoveKeyRingAside();
        using (var withoutKeys = new CretFlowApplication(_directory).WithSyntheticProfiles())
        {
            withoutKeys.Start();
        }

        // Act
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithSetting("CRETFLOW_KEYS_DIR", originalKeys);
        var connections = await SignInAndListAsync(application);

        // Assert
        Assert.Equal(("connected", null), connections["Contoso"]);
        Assert.Equal(("connected", null), connections["Fabrikam"]);
        Assert.Equal(("reauthorizationRequired", "grantRejected"), connections["Northwind Traders"]);
        Assert.Equal(before, StoredValues());
        Assert.Equal(ContosoRefreshToken, ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, before["Contoso"].RefreshToken!));
        Assert.Equal(FabrikamSecret, ConnectionSeed.Unprotect(application, CredentialKind.ClientSecret, before["Fabrikam"].ClientSecret!));
        Assert.Empty(await OpenItemsAsync(application));
        Assert.Equal(2L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems WHERE ResolvedAt IS NOT NULL"));
    }

    [Fact]
    public async Task Start_DatabaseAndKeyRingCopiedToNewDirectories_DecryptsTheStoredRefreshToken()
    {
        // Arrange
        await SeedThreeConnectionsAsync();
        var stored = StoredValues();
        using var moved = new TestDirectory();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        CopyDirectory(_directory.DataDirectory, moved.DataDirectory);
        CopyDirectory(_directory.KeysDirectory, moved.KeysDirectory);

        // Act
        using var application = new CretFlowApplication(moved).WithSyntheticProfiles();
        var connections = await SignInAndListAsync(application);

        // Assert
        Assert.Equal(("connected", null), connections["Contoso"]);
        Assert.Equal(ContosoRefreshToken, ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, stored["Contoso"].RefreshToken!));
    }

    // The second instance's clock is fake and starts before the first instance's lease ends, so the second cannot take
    // the lease while the first runs; until it does, it refuses requests on connections (S-043), so the connections are
    // read on the first instance meanwhile. Its check and its lease renewal tick on the same schedule in either order, so
    // the check may see the taken lease one tick later.
    [Fact]
    public async Task SecondInstance_EmptyKeyRingWhileTheFirstHoldsTheLease_ChangesNoConnectionUntilItTakesTheLease()
    {
        // Arrange
        await SeedThreeConnectionsAsync();
        var before = StoredValues();
        var emptyKeys = Path.Combine(_directory.Root, "keys-empty");
        Directory.CreateDirectory(emptyKeys);
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles();
        first.Start();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));
        using var second = new CretFlowApplication(_directory).WithSyntheticProfiles().WithSetting("CRETFLOW_KEYS_DIR", emptyKeys).WithTimeProvider(time);
        using var browser = new Browser(second);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        using var refusedWhileTheFirstRuns = await browser.SendAsync(HttpMethod.Get, "/api/connections");
        using var firstBrowser = new Browser(first);
        Assert.Equal(HttpStatusCode.NoContent, await firstBrowser.SignInAsync());
        var whileTheFirstRuns = await ListAsync(firstBrowser);
        var storedWhileTheFirstRuns = StoredValues();

        // Act
        first.Dispose();
        var lease = second.Services.GetRequiredService<InstanceLeaseHolder>();
        time.Advance(InstanceLeaseHolder.RenewalInterval);
        await Eventually.WaitUntilAsync("the second instance to take the lease", () => lease.IsHeld);
        time.Advance(InstanceLeaseHolder.RenewalInterval);
        await Eventually.WaitUntilAsync("the second instance to set the connections aside", async _ =>
            (await ListAsync(browser))["Fabrikam"] == ("reauthorizationRequired", "keysMissing"));
        var afterTheLease = await ListAsync(browser);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refusedWhileTheFirstRuns.StatusCode);
        Assert.Equal(("connected", null), whileTheFirstRuns["Contoso"]);
        Assert.Equal(("connected", null), whileTheFirstRuns["Fabrikam"]);
        Assert.Equal(("reauthorizationRequired", "grantRejected"), whileTheFirstRuns["Northwind Traders"]);
        Assert.Equal(before, storedWhileTheFirstRuns);
        Assert.Equal(("reauthorizationRequired", "keysMissing"), afterTheLease["Contoso"]);
        Assert.Equal(("reauthorizationRequired", "keysMissing"), afterTheLease["Fabrikam"]);
        Assert.Equal(("reauthorizationRequired", "grantRejected"), afterTheLease["Northwind Traders"]);
        Assert.Equal(before, StoredValues());
    }

    private async Task SeedThreeConnectionsAsync()
    {
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        await ConnectionSeed.ConnectedAsync(application, "Contoso", ContosoRefreshToken, ContosoSecret);
        await ConnectionSeed.ConnectedAsync(application, "Fabrikam", FabrikamRefreshToken, FabrikamSecret);
        await ConnectionSeed.ConnectedAsync(application, "Northwind Traders", NorthwindRefreshToken, clientSecret: null, ReauthorizationReason.GrantRejected);
    }

    private Dictionary<string, (string? RefreshToken, string? ClientSecret)> StoredValues() =>
        Labels.ToDictionary(label => label, label => ConnectionSeed.StoredValues(_directory, label));

    // The key ring stays on disk beside the data, as a wrong mount leaves it; the configured directory is empty.
    private string MoveKeyRingAside()
    {
        var originalKeys = Path.Combine(_directory.Root, "keys-original");
        Directory.Move(_directory.KeysDirectory, originalKeys);
        Directory.CreateDirectory(_directory.KeysDirectory);
        return originalKeys;
    }

    private static async Task<List<JsonElement>> OpenItemsAsync(CretFlowApplication application)
    {
        using var browser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        return await AttentionTests.ItemsAsync(browser);
    }

    private static async Task<Dictionary<string, (string? State, string? Reason)>> SignInAndListAsync(CretFlowApplication application)
    {
        using var browser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        return await ListAsync(browser);
    }

    private static async Task<Dictionary<string, (string? State, string? Reason)>> ListAsync(Browser browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return body.GetProperty("connections").EnumerateArray().ToDictionary(
            connection => connection.GetProperty("label").GetString()!,
            connection => (connection.GetProperty("state").GetString(), connection.GetProperty("reason").GetString()));
    }

    // SQLite holds the files open while the application runs; reading beside it needs to share them.
    private static byte[] ReadShared(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static bool Contains(byte[] content, string value) =>
        content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)) >= 0 || content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(value)) >= 0;

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }
}
