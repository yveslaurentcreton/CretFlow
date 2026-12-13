using System.Net;
using System.Text.Json;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// The data of one appointment's history (REQ-080) and the title search, over runs of the real shape processor.
public sealed class LinkHistoryTests : IDisposable
{
    private const string Subject = "Contoso quarterly budget review";

    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // REQ-080, first scenario, the data half.
    [Fact]
    public async Task History_InvitationSeenUnansweredThenAcceptedThenMoved_ListsThreeItemsNewestFirstWithTheirChangedFields()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var invitation = ShapedFlow.Invitation("event-1", Subject, RunWorld.At(14, 10));
        var accepted = invitation with { ResponseStatus = ResponseStatus.Accepted };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(invitation));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(accepted));
        _world.Source.Batch("cursor-2", "cursor-3", SyntheticSource.Upsert(accepted with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) }));
        var runs = new List<Guid>();
        for (var run = 0; run < 3; run++)
        {
            runs.Add((await _world.RunAsync(flowId)).RunId());
        }

        var link = Assert.Single(await _world.LinksAsync(flowId));
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var history = await HistoryApi.GetAsync(browser, $"/api/links/{link.Id}/history");

        // Assert
        Assert.Equal((link.Id, flowId, "active", link.TargetId), (history.GetProperty("linkId").GetGuid(), history.GetProperty("flowId").GetGuid(), history.GetProperty("linkState").GetString(), history.GetProperty("targetEventId").GetString()));
        var items = history.GetProperty("items");
        Assert.Equal(["updated", "updated", "created"], HistoryApi.Strings(items, "action"));
        Assert.Equal(Enumerable.Reverse(runs), items.EnumerateArray().Select(item => item.GetProperty("runId").GetGuid()));
        Assert.Equal([("time", "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z", "2026-12-14T11:00:00Z/2026-12-14T11:30:00Z")], Fields(items[0]));
        Assert.Equal([("responseState", "notResponded", "accepted")], Fields(items[1]));
        Assert.Equal(
            [("time", null, "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z"), ("title", null, Subject), ("responseState", null, "notResponded")],
            Fields(items[2]));
        Assert.All(items.EnumerateArray(), item => Assert.Equal(Subject, item.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task History_LinkRemovedAfterACancellation_ShowsTheStateRemovedWithoutATargetEvent()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10));
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { IsCancelled = true }));
        await _world.RunAsync(flowId);
        var linkId = Assert.Single(await _world.LinksAsync(flowId)).Id;
        await _world.RunAsync(flowId);
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var history = await HistoryApi.GetAsync(browser, $"/api/links/{linkId}/history");

        // Assert
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Equal(("removed", JsonValueKind.Null, flowId), (history.GetProperty("linkState").GetString(), history.GetProperty("targetEventId").ValueKind, history.GetProperty("flowId").GetGuid()));
        Assert.Equal(["removed", "created"], HistoryApi.Strings(history.GetProperty("items"), "action"));
    }

    [Fact]
    public async Task History_UnknownLink_Answers404()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, $"/api/links/{Guid.NewGuid()}/history");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    // REQ-080, third scenario, the data half.
    [Fact]
    public async Task Search_TitleWithinTheRetention_FindsTheItemAndAfterTheRetentionDoesNot()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world, "Contoso mirror");
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert(ShapedFlow.Invitation("event-1", Subject, RunWorld.At(14, 10))),
            SyntheticSource.Upsert("event-2", "Fabrikam kickoff", RunWorld.At(15, 10)));
        var runId = (await _world.RunAsync(flowId)).RunId();
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var within = await HistoryApi.GetAsync(browser, "/api/runs/search?q=QUARTERLY%20budget");
        await ShapedFlow.AgeRunAsync(_world, runId, TimeSpan.FromDays(30));
        var beforeTheJob = await HistoryApi.GetAsync(browser, "/api/runs/search?q=quarterly");
        await ShapedFlow.ApplyRetentionAsync(_world);
        var afterTheJob = await HistoryApi.GetAsync(browser, "/api/runs/search?q=quarterly");

        // Assert
        var match = Assert.Single(within.GetProperty("items").EnumerateArray());
        Assert.Equal((flowId, "Contoso mirror"), (match.GetProperty("flowId").GetGuid(), match.GetProperty("flowName").GetString()));
        Assert.Equal((runId, Subject), (match.GetProperty("item").GetProperty("runId").GetGuid(), match.GetProperty("item").GetProperty("title").GetString()));
        Assert.Empty(beforeTheJob.GetProperty("items").EnumerateArray());
        Assert.Empty(afterTheJob.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Search_TextWithLikeWildcards_MatchesThemLiterally()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso 100% review", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Contoso 1000 review", RunWorld.At(15, 10)),
            SyntheticSource.Upsert("event-3", "Fabrikam a_b plan", RunWorld.At(16, 10)),
            SyntheticSource.Upsert("event-4", "Fabrikam axb plan", RunWorld.At(17, 10)),
            SyntheticSource.Upsert("event-5", @"Northwind c\d plan", RunWorld.At(18, 10)),
            SyntheticSource.Upsert("event-6", @"Northwind c\\d plan", RunWorld.At(19, 10)));
        await _world.RunAsync(flowId);
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var percent = await HistoryApi.GetAsync(browser, "/api/runs/search?q=" + Uri.EscapeDataString("100%"));
        var underscore = await HistoryApi.GetAsync(browser, "/api/runs/search?q=" + Uri.EscapeDataString("a_b"));
        var backslash = await HistoryApi.GetAsync(browser, "/api/runs/search?q=" + Uri.EscapeDataString(@"c\d"));
        var blank = await browser.StatusAsync(HttpMethod.Get, "/api/runs/search?q=%20");
        var longest = await browser.StatusAsync(HttpMethod.Get, "/api/runs/search?q=" + new string('a', 200));
        var tooLong = await browser.StatusAsync(HttpMethod.Get, "/api/runs/search?q=" + new string('a', 201));

        // Assert
        Assert.Equal(["Contoso 100% review"], Titles(percent));
        Assert.Equal(["Fabrikam a_b plan"], Titles(underscore));
        Assert.Equal([@"Northwind c\d plan"], Titles(backslash));
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.BadRequest), (blank, longest, tooLong));
    }

    private static List<string?> Titles(JsonElement found) =>
        [.. found.GetProperty("items").EnumerateArray().Select(match => match.GetProperty("item").GetProperty("title").GetString())];

    private static List<(string?, string?, string?)> Fields(JsonElement item) =>
        [.. item.GetProperty("fields").EnumerateArray().Select(field => (field.GetProperty("field").GetString(), field.GetProperty("before").GetString(), field.GetProperty("after").GetString()))];
}
