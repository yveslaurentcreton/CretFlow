using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// S-055: "Remove them" and "Keep them" carry the held links that were shown (REQ-028). The request is input from a
// browser: it is checked and bounded before anything is read, a set that is not exactly the stored marks is refused,
// and a refused request changes nothing.
public sealed class HeldRemovalsPreconditionTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // A request that does not say which links were shown is not an answer: it is refused before the flow is read.
    [Theory]
    [InlineData("remove", "none")]
    [InlineData("keep", "none")]
    [InlineData("remove", "notJson")]
    [InlineData("remove", "empty")]
    [InlineData("keep", "null")]
    [InlineData("remove", "text")]
    [InlineData("keep", "notAnId")]
    [InlineData("remove", "nullAmongIds")]
    [InlineData("remove", "tooMany")]
    public async Task HeldRemovals_RequestThatDoesNotNameTheLinksThatWereShown_AnswersBadRequestAndChangesNothing(string choice, string body)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var before = await StoredAsync(flowId);
        using var content = body switch
        {
            "none" => null,
            "notJson" => new StringContent("linkIds", System.Text.Encoding.UTF8, "application/json"),
            "empty" => JsonContent.Create(new { }),
            "null" => JsonContent.Create(new { linkIds = (Guid[]?)null }),
            "text" => JsonContent.Create(new { linkIds = string.Join(' ', shown) }),
            "notAnId" => JsonContent.Create(new { linkIds = shown.Select(id => id.ToString()).Append("event-000") }),
            "nullAmongIds" => JsonContent.Create(new { linkIds = shown.Select(id => (Guid?)id).Append(null) }),
            _ => (HttpContent)JsonContent.Create(new { linkIds = Enumerable.Range(0, 20_001).Select(_ => Guid.NewGuid()) }),
        };

        // Act
        using var response = await PostAsync(browser, $"/api/flows/{flowId}/held-removals/{choice}", content);
        using var unknown = await PostAsync(browser, $"/api/flows/{Guid.NewGuid()}/held-removals/{choice}", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("linkIds", out _));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(before, await StoredAsync(flowId));
    }

    // Anything but exactly the stored marks is a set that differs: an id that is no link, a held link of another flow,
    // fewer links, more links, none, one of them twice in place of another, and all of them with one repeated.
    [Theory]
    [InlineData("remove", "unknown")]
    [InlineData("keep", "unknown")]
    [InlineData("remove", "foreign")]
    [InlineData("keep", "foreign")]
    [InlineData("remove", "fewer")]
    [InlineData("keep", "fewer")]
    [InlineData("remove", "more")]
    [InlineData("keep", "more")]
    [InlineData("remove", "none")]
    [InlineData("keep", "none")]
    [InlineData("remove", "twice")]
    [InlineData("keep", "twice")]
    [InlineData("remove", "repeated")]
    [InlineData("keep", "repeated")]
    public async Task HeldRemovals_SetThatIsNotExactlyTheStoredMarks_AnswersConflictAndChangesNothing(string choice, string difference)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var otherId = await HeldAsync("Fabrikam mirror", "other");
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var ofTheOther = await HeldRemovalsApi.ShownAsync(browser, otherId);
        var sent = difference switch
        {
            "unknown" => shown.Skip(1).Append(Guid.NewGuid()),
            "foreign" => shown.Skip(1).Append(ofTheOther[0]),
            "fewer" => shown.Skip(1),
            "more" => shown.Append(Guid.NewGuid()),
            "none" => Enumerable.Empty<Guid>(),
            "repeated" => shown.Append(shown[0]),
            _ => shown.Skip(1).Append(shown[1]),
        };
        var before = await StoredAsync(flowId);
        var otherBefore = await StoredAsync(otherId);
        var requests = _world.Target.Requests.Count;

        // Act
        using var response = await HeldRemovalsApi.SendAsync(browser, flowId, choice, sent);

        // Assert
        Assert.Equal((30, 30), (shown.Count, ofTheOther.Count));
        Assert.Equal((HttpStatusCode.Conflict, HeldRemovalsApi.Changed), (response.StatusCode, await HeldRemovalsApi.ReasonAsync(response)));
        Assert.Equal(before, await StoredAsync(flowId));
        Assert.Equal(otherBefore, await StoredAsync(otherId));
        Assert.Equal(requests, _world.Target.Requests.Count);
        Assert.DoesNotContain(await _world.ReadAsync(database => database.AttentionItems.AsNoTracking().ToListAsync()), item => item.ResolvedAt is not null);
    }

    // The set as it was shown is taken in whatever order the ids come.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_TheStoredMarksInAnotherOrder_AreAnswered(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);

        // Act
        using var response = await HeldRemovalsApi.SendAsync(browser, flowId, choice, shown.Reverse());

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, choice == "remove"), (flow.State, flow.GuardWaivedForNextRun));
        Assert.Equal(choice == "keep" ? 30 : 0, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
        Assert.Single(await _world.ReadAsync(database => database.AttentionItems.AsNoTracking().ToListAsync()), item => item.ResolvedAt is not null);
    }

    // A calendar's whole window can be held, so a request may name thousands of links: more than the 256 KB that the
    // other requests about flows may hold, up to its own bound.
    [Fact]
    public async Task HeldRemovals_SevenThousandHeldLinks_AreListedAndAnsweredWithTheirIds()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        await _world.ReadAsync(async database =>
        {
            var now = _world.Clock.GetUtcNow().UtcDateTime;
            for (var index = 0; index < 6_970; index++)
            {
                var start = RunWorld.At(11, 0).AddMinutes(index);
                var link = Link.Create(Guid.NewGuid(), flowId, $"more-{index:0000}", new LinkEntry { TargetId = $"target-{index:0000}", Generation = 0, ContentHash = "hash", StartUtc = start, EndUtc = start.AddMinutes(30) }, MirrorMark.None, now);
                link.Hold(now);
                database.Links.Add(link);
            }

            return await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);

        // Act
        using var differs = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown.Skip(1));
        using var response = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown);

        // Assert
        Assert.Equal(7_000, shown.Count);
        Assert.True(JsonSerializer.Serialize(new { linkIds = shown }).Length > FlowRoutes.MaximumRequestBodySize);
        Assert.Equal((HttpStatusCode.Conflict, HeldRemovalsApi.Changed), (differs.StatusCode, await HeldRemovalsApi.ReasonAsync(differs)));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(7_000, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
    }

    // A body beyond the bound of these two requests is not read.
    [Fact]
    public async Task HeldRemovals_BodyLargerThanItsBound_IsAnsweredPayloadTooLarge()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var before = await StoredAsync(flowId);
        using var content = JsonContent.Create(new { linkIds = Enumerable.Range(0, 30_000).Select(_ => Guid.NewGuid()) });

        // Act
        using var response = await PostAsync(browser, $"/api/flows/{flowId}/held-removals/remove", content);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(before, await StoredAsync(flowId));
    }

    private static async Task<HttpResponseMessage> PostAsync(Browser browser, string path, HttpContent? content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = content };
        return await browser.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // An active flow with 30 mirrors whose snapshot then lacks all of them: held, paused, one open item.
    private async Task<Guid> HeldAsync(string name = "Contoso mirror", string prefix = "event")
    {
        var flowId = await _world.ActiveFlowAsync(name);
        var events = Enumerable.Range(0, 30).Select(index => SyntheticSource.Upsert($"{prefix}-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        return flowId;
    }

    // What a refused request must leave as it was: the flow's row, its links' states and marks, and its open items.
    private async Task<string> StoredAsync(Guid flowId)
    {
        var flow = await _world.FlowAsync(flowId);
        var links = await _world.LinksAsync(flowId);
        var items = await _world.ReadAsync(database => database.AttentionItems.AsNoTracking()
            .Where(item => item.SubjectKind == AttentionSubjectKinds.Flow && item.SubjectId == flowId)
            .OrderBy(item => item.Id)
            .ToListAsync());
        return JsonSerializer.Serialize(new
        {
            flow.Version,
            State = flow.State.ToString(),
            PauseReason = flow.PauseReason?.ToString(),
            flow.GuardWaivedForNextRun,
            flow.NextDueAt,
            Links = links.Select(link => new { link.Id, State = link.State.ToString(), link.HeldForRemovalAt }),
            Items = items.Select(item => new { item.Id, item.Kind, item.ResolvedAt, item.LastSeenAt, item.Details.Count }),
        });
    }
}
