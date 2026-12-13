using System.Net;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// The earlier versions of a flow: listed newest first in pages, and kept up to a fixed number per flow (found in the
// review of S-020).
public sealed class FlowVersionHistoryTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Versions_MoreThanOnePage_AreAnsweredNewestFirstInPages()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await SaveVersionsAsync(application, flowId, definition, count: 60);

        // Act
        var first = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}/versions");
        var second = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}/versions?before={first.GetProperty("nextBefore").GetInt64()}");
        var small = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}/versions?limit=5&before=30");

        // Assert
        Assert.Equal(Enumerable.Range(11, 50).Reverse().Select(version => (long)version), Versions(first));
        Assert.Equal(11, first.GetProperty("nextBefore").GetInt64());
        Assert.Equal(Enumerable.Range(1, 10).Reverse().Select(version => (long)version), Versions(second));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("nextBefore").ValueKind);
        Assert.Equal([29L, 28, 27, 26, 25], Versions(small));
        Assert.Equal(25, small.GetProperty("nextBefore").GetInt64());
        var version1 = first.GetProperty("versions")[49];
        Assert.Equal(11, version1.GetProperty("version").GetInt64());
        Assert.True(version1.GetProperty("definition").TryGetProperty("nodes", out _));
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=101")]
    [InlineData("before=0")]
    public async Task Versions_PageOutsideItsRange_AnswersBadRequest(string query)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, $"/api/flows/{flowId}/versions?{query}");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    // The retention rule: a save that keeps one more earlier version than allowed removes the oldest in the same save.
    [Fact]
    public async Task SaveDefinition_FlowWithTheMostEarlierVersionsKept_RemovesTheOldestInTheSameSave()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await SaveVersionsAsync(application, flowId, definition, count: FlowVersionHistory.KeptVersions);
        Assert.Equal(Enumerable.Range(1, FlowVersionHistory.KeptVersions).Select(version => (long)version), await StoredVersionsAsync(application, flowId));
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 365;

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { definition, expectedVersion = FlowVersionHistory.KeptVersions + 1 });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FlowVersionHistory.KeptVersions + 2, (await FlowManagementSeed.JsonAsync(response)).GetProperty("version").GetInt64());
        Assert.Equal(Enumerable.Range(2, FlowVersionHistory.KeptVersions).Select(version => (long)version), await StoredVersionsAsync(application, flowId));
    }

    private static List<long> Versions(System.Text.Json.JsonElement page) =>
        [.. page.GetProperty("versions").EnumerateArray().Select(version => version.GetProperty("version").GetInt64())];

    // Saves the definition count times, each with another window, so the flow keeps count earlier versions.
    private static async Task SaveVersionsAsync(CretFlowApplication application, Guid flowId, JsonObject definition, int count)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var flows = scope.ServiceProvider.GetRequiredService<IFlowRepository>();
        var flow = (await flows.FindAsync(flowId, TestContext.Current.CancellationToken))!;
        for (var i = 0; i < count; i++)
        {
            FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 2 + (i % 2);
            var earlier = flow.SaveDefinition(FlowDefinition.FromJson(definition.ToJsonString()), FlowSeed.CreatedAt.AddMinutes(i + 1));
            flows.AddVersion(earlier!);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<List<long>> StoredVersionsAsync(CretFlowApplication application, Guid flowId)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        return await database.FlowVersions.Where(version => version.FlowId == flowId).OrderBy(version => version.Version).Select(version => version.Version).ToListAsync(TestContext.Current.CancellationToken);
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles();
}
