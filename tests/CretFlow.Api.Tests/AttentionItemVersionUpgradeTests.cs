using System.Net;
using CretFlow.Api.Data;
using CretFlow.Api.Tests.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The AttentionItemVersion migration (S-055), on a database at the schema of main before it (the FlowEnabledAt
// migration) with an open and a resolved item: both get version 0 and are otherwise as they were, and an answer to the
// open item advances its version. The application runs on a clock of the test's, a day after the items' times: a
// resolved item is listed and kept for 30 days.
public sealed class AttentionItemVersionUpgradeTests : IDisposable
{
    private const string PreviousMigration = "20261214043536_FlowEnabledAt";
    private const string OpenItem = "00000000-0000-0000-0000-000000000031";
    private const string ResolvedItem = "00000000-0000-0000-0000-000000000032";

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_DatabaseWithAttentionItemsBeforeTheMigration_BacksUpFirstThenAddsTheVersionAsZeroAndKeepsTheItems()
    {
        // Arrange
        var flowId = await CreateDatabaseBeforeTheMigrationAsync();
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);

        // Act
        using var browser = new Browser(application);
        var signIn = await browser.SignInAsync();
        var open = (await FlowManagementSeed.GetAsync(browser, "/api/attention?state=open")).GetProperty("items");
        var resolved = (await FlowManagementSeed.GetAsync(browser, "/api/attention?state=resolved")).GetProperty("items");
        var upgraded = Rows();
        var retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signIn);
        var backup = Assert.Single(_directory.Backups("pre-migration"));
        Assert.Equal(PreviousMigration, SqliteFile.Scalar(backup, """SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1"""));
        Assert.False(SqliteFile.HasColumn(backup, "AttentionItems", "Version"));
        Assert.Equal(
            [
                (OpenItem, 0L, "flow.itemFailed", "2026-12-10 09:00:00", "2026-12-10 10:00:00", null, """{"action":"retryItems","count":1}"""),
                (ResolvedItem, 0L, "flow.googleUsageLimit", "2026-12-09 09:00:00", "2026-12-09 10:00:00", "2026-12-09 11:00:00", """{"reason":"googleQuota","providerCode":"quotaExceeded","action":"resumeFlow"}"""),
            ],
            upgraded);
        Assert.Equal((OpenItem, 1), (Assert.Single(open.EnumerateArray()).GetProperty("id").GetString(), open[0].GetProperty("details").GetProperty("count").GetInt32()));
        Assert.Equal(ResolvedItem, Assert.Single(resolved.EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NoContent, retried);
        var answered = Rows();
        Assert.Equal((1L, 0L), (answered[0].Version, answered[1].Version));
        Assert.Equal("2026-12-11 09:00:00", answered[0].ResolvedAt);
    }

    // Every kind the release before the migration stores, once open and once resolved: each keeps its row with version
    // 0 and is listed in its state with what it says.
    [Fact]
    public async Task Start_DatabaseWithAnOpenAndAResolvedItemOfEveryKind_KeepsAndListsEachWithVersionZero()
    {
        // Arrange
        var flowId = await CreateDatabaseBeforeTheMigrationAsync(insertItems: false);
        var connectionId = (string)SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM Connections ORDER BY Label LIMIT 1")!;
        var kinds = new (string Kind, string SubjectKind, string SubjectId, string Details)[]
        {
            ("connection.reauthorizationRequired", "connection", connectionId, """{"reason":"grantRejected","providerCode":"AADSTS70008","oAuthError":"invalid_grant","errorCodes":[70008],"stage":"refresh","action":"reauthorize"}"""),
            ("connection.secretExpiresSoon", "connection", connectionId, """{"reason":"expiresSoon","secretExpiresOn":"2026-12-20","action":"updateSecret"}"""),
            ("flow.removalsHeld", "flow", flowId, """{"reason":"removalsHeld","action":"removeHeld","actions":["removeHeld","keepHeld"],"count":30,"threshold":25}"""),
            ("flow.itemFailed", "flow", flowId, """{"action":"retryItems","count":2}"""),
            ("flow.googleUsageLimit", "flow", flowId, """{"reason":"googleQuota","providerCode":"quotaExceeded","action":"resumeFlow"}"""),
            ("flow.targetCalendarMissing", "flow", flowId, """{"reason":"targetCalendarMissing","action":"resumeFlow"}"""),
            ("flow.definitionNotRunnable", "flow", flowId, """{"reason":"definitionNotRunnable","action":"resumeFlow"}"""),
            ("flow.late", "flow", flowId, "{}"),
            ("flow.orphansKept", "flow", flowId, """{"reason":"orphansKept","count":25,"threshold":20}"""),
            ("flow.deletionIncomplete", "flow", flowId, """{"reason":"google.503","action":"retryDeletion","actions":["retryDeletion","keepRemaining"],"count":4}"""),
        };
        var statements = kinds.SelectMany((kind, index) => new[]
        {
            $"INSERT INTO AttentionItems (Id, Kind, SubjectKind, SubjectId, FirstSeenAt, LastSeenAt, ResolvedAt, Details) VALUES ('00000000-0000-0000-0000-0000000001{index:00}', '{kind.Kind}', '{kind.SubjectKind}', '{kind.SubjectId}', '2026-12-09 09:00:00', '2026-12-09 10:00:00', '2026-12-09 11:00:00', '{kind.Details}');",
            $"INSERT INTO AttentionItems (Id, Kind, SubjectKind, SubjectId, FirstSeenAt, LastSeenAt, ResolvedAt, Details) VALUES ('00000000-0000-0000-0000-0000000002{index:00}', '{kind.Kind}', '{kind.SubjectKind}', '{kind.SubjectId}', '2026-12-10 09:00:00', '2026-12-10 10:00:00', NULL, '{kind.Details}');",
        });
        SqliteFile.Execute(_directory.DatabasePath, string.Join('\n', statements));
        var before = Rows(withVersion: false);
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock).WithoutPeriodicServices();

        // Act
        using var browser = new Browser(application);
        var signIn = await browser.SignInAsync();
        var open = (await FlowManagementSeed.GetAsync(browser, "/api/attention?state=open")).GetProperty("items").EnumerateArray().ToList();
        var resolved = (await FlowManagementSeed.GetAsync(browser, "/api/attention?state=resolved")).GetProperty("items").EnumerateArray().ToList();

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signIn);
        Assert.Single(_directory.Backups("pre-migration"));
        var after = Rows();
        Assert.Equal(20, after.Count);
        Assert.All(after, row => Assert.Equal(0L, row.Version));
        Assert.Equal(before.Select(row => row with { Version = 0 }), after);
        foreach (var (items, prefix, resolvedAt) in new[] { (open, "00000000-0000-0000-0000-0000000002", (string?)null), (resolved, "00000000-0000-0000-0000-0000000001", "2026-12-09T11:00:00Z") })
        {
            Assert.Equal(
                kinds.Select((kind, index) => (Id: $"{prefix}{index:00}", kind.Kind)).OrderBy(item => item.Id, StringComparer.Ordinal),
                items.Select(item => (Id: item.GetProperty("id").GetString()!, Kind: item.GetProperty("kind").GetString()!)).OrderBy(item => item.Id, StringComparer.Ordinal));
            Assert.All(items, item => Assert.Equal(resolvedAt, item.GetProperty("resolvedAt").GetString()));
        }

        var listedOpen = open.ToDictionary(item => item.GetProperty("kind").GetString()!);
        Assert.Equal((30, 25), (listedOpen["flow.removalsHeld"].GetProperty("details").GetProperty("count").GetInt32(), listedOpen["flow.removalsHeld"].GetProperty("details").GetProperty("threshold").GetInt32()));
        Assert.Equal(["removeHeld", "keepHeld"], listedOpen["flow.removalsHeld"].GetProperty("actions").EnumerateArray().Select(action => action.GetProperty("kind").GetString()));
        Assert.Equal("quotaExceeded", listedOpen["flow.googleUsageLimit"].GetProperty("details").GetProperty("providerCode").GetString());
        Assert.Equal("updateSecret", listedOpen["connection.secretExpiresSoon"].GetProperty("action").GetProperty("kind").GetString());
    }

    // withVersion: false before the migration, which has no such column; each row then reads as version 0.
    private List<(string Id, long Version, string Kind, string FirstSeenAt, string LastSeenAt, string? ResolvedAt, string Details)> Rows(bool withVersion = true)
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT Id, {(withVersion ? "Version" : "0")}, Kind, FirstSeenAt, LastSeenAt, ResolvedAt, Details FROM AttentionItems ORDER BY Id";
        using var reader = command.ExecuteReader();
        var rows = new List<(string, long, string, string, string, string?, string)>();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6)));
        }

        return rows;
    }

    // The current build creates the owner and a flow; the database then goes back down to the migration before and, with
    // insertItems, gets an open item of the flow's abandoned items and a resolved item of an earlier pause.
    private async Task<string> CreateDatabaseBeforeTheMigrationAsync(bool insertItems = true)
    {
        using (var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock))
        {
            using var browser = await Browser.WithOwnerAsync(application);
            await FlowSeed.MirrorAsync(application);
        }

        var options = new DbContextOptionsBuilder<CretFlowDbContext>().UseSqlite($"Data Source={_directory.DatabasePath};Pooling=False").Options;
        await using (var context = new CretFlowDbContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync(PreviousMigration, TestContext.Current.CancellationToken);
        }

        Assert.False(SqliteFile.HasColumn(_directory.DatabasePath, "AttentionItems", "Version"));
        var flowId = (string)SqliteFile.Scalar(_directory.DatabasePath, "SELECT Id FROM Flows")!;
        if (insertItems)
        {
            SqliteFile.Execute(_directory.DatabasePath, $$"""
            INSERT INTO AttentionItems (Id, Kind, SubjectKind, SubjectId, FirstSeenAt, LastSeenAt, ResolvedAt, Details)
            VALUES ('{{OpenItem}}', 'flow.itemFailed', 'flow', '{{flowId}}', '2026-12-10 09:00:00', '2026-12-10 10:00:00', NULL, '{"action":"retryItems","count":1}');
            INSERT INTO AttentionItems (Id, Kind, SubjectKind, SubjectId, FirstSeenAt, LastSeenAt, ResolvedAt, Details)
            VALUES ('{{ResolvedItem}}', 'flow.googleUsageLimit', 'flow', '{{flowId}}', '2026-12-09 09:00:00', '2026-12-09 10:00:00', '2026-12-09 11:00:00', '{"reason":"googleQuota","providerCode":"quotaExceeded","action":"resumeFlow"}');
            """);
        }

        foreach (var backup in _directory.Backups("pre-migration"))
        {
            File.Delete(backup);
        }

        return flowId;
    }
}
