using System.Net;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// Deleting a flow through the API (REQ-018, S-050): DELETE /api/flows/{id} with keep or remove, and for a flow whose
// removal is stuck, retry or keep the rest. The fake clock is never moved, so the scheduler never starts the removal
// here; the removal itself is tested in FlowDeletionRunTests and FlowDeletionMirrorTests.
public sealed class FlowDeletionEndpointsTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    // "Keep" disables an active or paused flow first, as the flow's states require: no 409 illegalTransition.
    [Theory]
    [InlineData(nameof(FlowState.Disabled))]
    [InlineData(nameof(FlowState.Active))]
    [InlineData(nameof(FlowState.Paused))]
    public async Task Delete_KeepInEveryStateTheOwnerSees_AnswersNoContentAndDeletesTheFlowWithItsLinksAndRetryItems(string stateName)
    {
        var state = Enum.Parse<FlowState>(stateName);

        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await MirrorsAsync(application, flowId, 2);
        await RetryItemAsync(application, flowId);
        await EarlierVersionAsync(application, flowId);
        await IntoAsync(application, flowId, state);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "keep" });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(HttpMethod.Get, $"/api/flows/{flowId}"));
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
        Assert.Equal((0, 0, 0), await ReadAsync(application, async database => (await database.Links.CountAsync(), await database.RetryItems.CountAsync(), await database.FlowVersions.CountAsync())));
    }

    [Fact]
    public async Task Delete_Remove_AnswersAcceptedWithTheMirrorsToRemoveAndShowsTheFlowDeletingAndDue()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await IntoAsync(application, flowId, FlowState.Active);
        await MirrorsAsync(application, flowId, 2);
        await FlowManagementSeed.LinkAsync(application, flowId, "event-retired", _clock.GetUtcNow().UtcDateTime.AddDays(-30), MirrorMark.None, retired: true);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(3, (await FlowManagementSeed.JsonAsync(response)).GetProperty("remaining").GetInt32());
        var listed = Assert.Single(await FlowManagementSeed.FlowsAsync(browser));
        Assert.Equal(("deleting", 3, false), (listed.GetProperty("state").GetString(), listed.GetProperty("linkCount").GetInt32(), listed.GetProperty("deletionStuck").GetBoolean()));
        var flow = await ReadAsync(application, database => database.Flows.AsNoTracking().SingleAsync(candidate => candidate.Id == flowId));
        Assert.Equal((FlowState.Deleting, (DeletionChoice?)DeletionChoice.Remove, (DateTime?)_clock.GetUtcNow().UtcDateTime), (flow.State, flow.DeletionChoice, flow.NextDueAt));
    }

    [Fact]
    public async Task Delete_FlowBeingDeleted_RefusesRemoveEnableAndRunNow()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        Assert.Equal(HttpStatusCode.Accepted, await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" }));

        // Act
        using var removeAgain = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });
        using var enable = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable");
        using var runNow = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/run");

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "illegalTransition"), (removeAgain.StatusCode, await ReasonAsync(removeAgain)));
        Assert.Equal((HttpStatusCode.Conflict, "illegalTransition"), (enable.StatusCode, await ReasonAsync(enable)));
        Assert.Equal((HttpStatusCode.Conflict, "flowNotActive"), (runNow.StatusCode, await ReasonAsync(runNow)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("maybe")]
    [InlineData("Keep")]
    public async Task Delete_WithoutAChoiceOfKeepOrRemove_IsRefusedNamingTheFieldAndChangesNothing(string? mirrors)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);

        // Act
        using var response = mirrors is null
            ? await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}")
            : await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await FlowManagementSeed.JsonAsync(response)).GetProperty("errors").TryGetProperty("mirrors", out _));
        Assert.Equal("disabled", (await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}")).GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("DELETE", "")]
    [InlineData("POST", "/deletion/retry")]
    [InlineData("POST", "/deletion/keep")]
    public async Task Deletion_UnknownFlow_AnswersNotFound(string method, string path)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var status = await browser.StatusAsync(new HttpMethod(method), $"/api/flows/{Guid.NewGuid()}{path}", method == "DELETE" ? new { mirrors = "keep" } : null);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Theory]
    [InlineData("/deletion/retry")]
    [InlineData("/deletion/keep")]
    public async Task Deletion_FlowNotBeingDeleted_AnswersNotDeletingAndChangesNothing(string path)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}{path}");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal(("notDeleting", "disabled"), (problem.GetProperty("reason").GetString(), problem.GetProperty("state").GetString()));
        Assert.Equal("disabled", (await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}")).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Deletion_StuckRemoval_RetryMakesItDueAndResolvesTheItemAndKeepDeletesTheFlowWithTheRestKept()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await MirrorsAsync(application, flowId, 2);
        await StuckAsync(application, flowId);
        var stuck = Assert.Single(await FlowManagementSeed.FlowsAsync(browser)).GetProperty("deletionStuck").GetBoolean();

        // Act
        using var retry = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/deletion/retry");
        var afterRetry = Assert.Single(await FlowManagementSeed.FlowsAsync(browser));
        var items = await ReadAsync(application, database => database.AttentionItems.AsNoTracking().Where(item => item.SubjectId == flowId).ToListAsync());
        await StuckAsync(application, flowId);
        var keep = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/deletion/keep");

        // Assert
        Assert.True(stuck);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(2, (await FlowManagementSeed.JsonAsync(retry)).GetProperty("remaining").GetInt32());
        Assert.Equal(("deleting", false), (afterRetry.GetProperty("state").GetString(), afterRetry.GetProperty("deletionStuck").GetBoolean()));
        Assert.NotNull(Assert.Single(items).ResolvedAt);
        Assert.Equal(HttpStatusCode.NoContent, keep);
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
        Assert.Equal((0, 0), await ReadAsync(application, async database => (await database.Links.CountAsync(), await database.AttentionItems.CountAsync(item => item.SubjectId == flowId))));
    }

    // A deleted flow frees its source connection for a new flow (REQ-015), and no longer uses its target.
    [Fact]
    public async Task Delete_Keep_FreesTheSourceConnectionForANewFlowAndTheConnectionsOfTheirUser()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        using var beforeDelete = await FlowManagementSeed.CreateAsync(browser, "Contoso again", sourceId, targetId);

        // Act
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "keep" }));
        using var afterDelete = await FlowManagementSeed.CreateAsync(browser, "Contoso again", sourceId, targetId);

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "sourceInUse"), (beforeDelete.StatusCode, await ReasonAsync(beforeDelete)));
        Assert.Equal(HttpStatusCode.Created, afterDelete.StatusCode);
        var newFlowId = (await FlowManagementSeed.JsonAsync(afterDelete)).GetProperty("id").GetGuid();
        var connections = (await FlowManagementSeed.GetAsync(browser, "/api/connections")).GetProperty("connections").EnumerateArray().ToList();
        Assert.All(connections, connection => Assert.Equal([newFlowId], connection.GetProperty("usedBy").EnumerateArray().Select(user => user.GetProperty("id").GetGuid())));
    }

    // The flow's runs outlive it until their retention (REQ-018, REQ-059).
    [Fact]
    public async Task Delete_FlowWithRuns_TheRunsAreStillListedWithTheFlowsName()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        var runId = await FailedRunAsync(application, flowId, "Contoso mirror");

        // Act
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "keep" }));
        var history = await FlowManagementSeed.GetAsync(browser, $"/api/runs?flowId={flowId}");
        var run = await FlowManagementSeed.GetAsync(browser, $"/api/runs/{runId}");

        // Assert
        var entry = Assert.Single(history.GetProperty("entries").EnumerateArray());
        Assert.Equal((runId, "Contoso mirror"), (entry.GetProperty("id").GetGuid(), entry.GetProperty("flowName").GetString()));
        Assert.Equal("Contoso mirror", run.GetProperty("flowName").GetString());
    }

    // S-050 with S-026: a flow paused for Google's usage limit with an abandoned item, deleted with either choice, leaves
    // no attention item and no retry item behind.
    [Theory]
    [InlineData("keep")]
    [InlineData("remove")]
    public async Task Delete_FlowPausedForTheUsageLimitWithAnAbandonedItem_LeavesNoAttentionOrRetryItem(string mirrors)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await IntoAsync(application, flowId, FlowState.Active);
        await AbandonedItemAsync(application, flowId);
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow => flow.Pause(PauseReason.GoogleQuota, _clock.GetUtcNow().UtcDateTime));
        await using (var scope = application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<FlowFailureAttention>().PausedAsync(flowId, PauseReason.GoogleQuota, lastSuccessAt: null, _clock.GetUtcNow().UtcDateTime, TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var kindsBefore = await ReadAsync(application, database => database.AttentionItems.Where(item => item.SubjectId == flowId).Select(item => item.Kind).OrderBy(kind => kind).ToListAsync());

        // Act
        using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors });
        if (mirrors == "remove")
        {
            await using var scope = application.Services.CreateAsyncScope();
            Assert.Equal(DeletionRunEnd.Deleted, await scope.ServiceProvider.GetRequiredService<DeletionRun>().ExecuteAsync(flowId, TestContext.Current.CancellationToken));
        }

        // Assert
        Assert.Equal([AttentionKinds.FlowGoogleUsageLimit, AttentionKinds.FlowItemFailed], kindsBefore);
        Assert.True(response.IsSuccessStatusCode, $"DELETE answered {response.StatusCode}.");
        Assert.Equal((0, 0, 0), await ReadAsync(application, async database => (
            await database.Flows.CountAsync(),
            await database.RetryItems.CountAsync(),
            await database.AttentionItems.CountAsync(item => item.SubjectKind == AttentionSubjectKinds.Flow))));
    }

    // S-050 with S-025: a flow paused for removals the guard held, deleted with "keep", leaves no held mark and no
    // attention item behind ("remove": FlowDeletionRunTests.Remove_FlowPausedForHeldRemovals_…).
    [Fact]
    public async Task Delete_KeepFlowPausedForHeldRemovals_LeavesNoHeldMarkAndNoAttentionItem()
    {
        const string mirrors = "keep";

        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await IntoAsync(application, flowId, FlowState.Active);
        await MirrorsAsync(application, flowId, 3);
        await HeldRemovalsAsync(application, flowId);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal((0, 0, 0), await ReadAsync(application, async database => (
            await database.Flows.CountAsync(),
            await database.Links.CountAsync(),
            await database.AttentionItems.CountAsync(item => item.SubjectKind == AttentionSubjectKinds.Flow))));
    }

    // S-050 with S-025: the guard's two answers refuse a flow being deleted, and its stuck removal stays stuck.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovalCalls_FlowBeingDeleted_AreRefusedAndTheStuckRemovalStays(string choice)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await MirrorsAsync(application, flowId, 2);
        await StuckAsync(application, flowId);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/held-removals/{choice}", new { linkIds = Array.Empty<Guid>() });

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "nothingHeld"), (response.StatusCode, await ReasonAsync(response)));
        var flow = await ReadAsync(application, database => database.Flows.AsNoTracking().SingleAsync(candidate => candidate.Id == flowId));
        Assert.Equal((FlowState.Deleting, true, false), (flow.State, flow.IsDeletionStuck, flow.GuardWaivedForNextRun));
        Assert.Equal(2, await ReadAsync(application, database => database.Links.CountAsync(link => link.FlowId == flowId && link.State == LinkState.Active)));
    }

    // S-050 with S-026: the usage-limit resume and the retry of abandoned items refuse a flow being deleted, and leave its
    // stuck removal stuck; the flow's deletion item is listed with the flow's name and the mirrors that remain.
    [Fact]
    public async Task RetrySetCalls_FlowBeingDeleted_AreRefusedAndTheStuckRemovalStaysWithItsNamedItem()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await MirrorsAsync(application, flowId, 2);
        await StuckAsync(application, flowId);

        // Act
        using var resume = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");
        using var retryItems = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");
        var attention = await FlowManagementSeed.GetAsync(browser, "/api/attention");

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "notPaused"), (resume.StatusCode, await ReasonAsync(resume)));
        Assert.Equal((HttpStatusCode.Conflict, "flowDeleting"), (retryItems.StatusCode, await ReasonAsync(retryItems)));
        var flow = await ReadAsync(application, database => database.Flows.AsNoTracking().SingleAsync(candidate => candidate.Id == flowId));
        Assert.Equal((FlowState.Deleting, true), (flow.State, flow.IsDeletionStuck));
        var item = Assert.Single(attention.GetProperty("items").EnumerateArray());
        Assert.Equal(
            (AttentionKinds.FlowDeletionIncomplete, "Contoso mirror", 2, AttentionActions.RetryDeletion),
            (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("label").GetString(), item.GetProperty("details").GetProperty("count").GetInt32(), item.GetProperty("action").GetProperty("kind").GetString()));
        Assert.Equal([AttentionActions.RetryDeletion, AttentionActions.KeepRemaining], item.GetProperty("actions").EnumerateArray().Select(action => action.GetProperty("kind").GetString()));
    }

    // The deletion's calls change state: without a session, without the anti-forgery token or with a body over the
    // group's limit they are refused, and the flow, stuck in Deleting here so that each call would act, stays as it was.
    [Theory]
    [InlineData("signedOut")]
    [InlineData("noAntiforgeryToken")]
    [InlineData("bodyTooLarge")]
    public async Task Deletion_WithoutSessionOrTokenOrWithABodyOverTheLimit_IsRefusedAndChangesNothing(string refusal)
    {
        // Arrange
        using var application = Application();
        using var owner = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        var otherSourceId = await FlowSeed.Microsoft365Async(application, "Northwind Traders", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
        var otherTargetId = await FlowSeed.GoogleAsync(application, "Northwind Traders target");
        var otherId = await FlowSeed.FlowAsync(application, FlowSeed.Definition(otherSourceId, otherTargetId), "Northwind Traders mirror");
        await MirrorsAsync(application, flowId, 2);
        await StuckAsync(application, flowId);
        using var anonymous = new Browser(application);
        var browser = refusal == "signedOut" ? anonymous : owner;
        browser.SendsAntiforgeryToken = refusal != "noAntiforgeryToken";

        // Act: only the delete reads a body, so only its body meets the limit.
        HttpStatusCode[] statuses = refusal == "bodyTooLarge"
            ? [await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{otherId}", new { mirrors = "keep", padding = new string('x', 300 * 1024) })]
            :
            [
                await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{otherId}", new { mirrors = "keep" }),
                await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/deletion/retry"),
                await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/deletion/keep"),
            ];

        // Assert
        var expected = refusal switch
        {
            "signedOut" => HttpStatusCode.Unauthorized,
            "noAntiforgeryToken" => HttpStatusCode.BadRequest,
            _ => HttpStatusCode.RequestEntityTooLarge,
        };
        Assert.All(statuses, status => Assert.Equal(expected, status));
        owner.SendsAntiforgeryToken = true;
        var flows = await FlowManagementSeed.FlowsAsync(owner);
        Assert.Equal(2, flows.Count);
        var stuck = flows.Single(flow => flow.GetProperty("id").GetGuid() == flowId);
        Assert.Equal(("deleting", true, 2), (stuck.GetProperty("state").GetString(), stuck.GetProperty("deletionStuck").GetBoolean(), stuck.GetProperty("linkCount").GetInt32()));
        Assert.Single(await ReadAsync(application, database => database.AttentionItems.Where(item => item.SubjectId == flowId && item.ResolvedAt == null).ToListAsync()));
    }

    // S-056: a body over the limit that is sent without its length (chunked) fails while the delete reads it. It is
    // answered 413 as a refused request, not through the path for unhandled exceptions: nothing is logged as an error,
    // and the flow stays.
    [Theory]
    [InlineData("keep")]
    [InlineData("remove")]
    public async Task Delete_BodyOverTheLimitSentWithoutItsLength_IsAnsweredPayloadTooLargeAndChangesNothing(string mirrors)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await MirrorsAsync(application, flowId, 2);
        var body = System.Text.Json.JsonSerializer.Serialize(new { mirrors, padding = new string('x', 300 * 1024) });
        using var content = new StreamContent(new UnknownLengthStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = { { "Content-Type", "application/json" } } };
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri($"/api/flows/{flowId}", UriKind.Relative)) { Content = content };

        // Act
        using var response = await browser.Client.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(body.Length > FlowRoutes.MaximumRequestBodySize);
        Assert.Null(content.Headers.ContentLength);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Level >= Microsoft.Extensions.Logging.LogLevel.Error || entry.Exception is not null);
        var flow = Assert.Single(await FlowManagementSeed.FlowsAsync(browser), flow => flow.GetProperty("id").GetGuid() == flowId);
        Assert.Equal(("disabled", 2), (flow.GetProperty("state").GetString(), flow.GetProperty("linkCount").GetInt32()));
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);

    // A request body whose length is not known in advance, so that it is sent chunked.
    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private static async Task<string?> ReasonAsync(HttpResponseMessage response) => (await FlowManagementSeed.JsonAsync(response)).GetProperty("reason").GetString();

    private static async Task<T> ReadAsync<T>(CretFlowApplication application, Func<CretFlowDbContext, Task<T>> read)
    {
        await using var scope = application.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<CretFlowDbContext>());
    }

    private async Task MirrorsAsync(CretFlowApplication application, Guid flowId, int count)
    {
        for (var number = 1; number <= count; number++)
        {
            await FlowManagementSeed.LinkAsync(application, flowId, $"event-{number}", _clock.GetUtcNow().UtcDateTime.AddDays(number), MirrorMark.None);
        }
    }

    private async Task RetryItemAsync(CretFlowApplication application, Guid flowId)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var now = _clock.GetUtcNow().UtcDateTime;
        scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().RetryItems.Add(RetryItem.Create(Guid.NewGuid(), flowId, "event-1", RetryOperation.Upsert, "synthetic.refused", now, now));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // The flow paused for removals the guard held: every link held, and the flow.removalsHeld item, as a held run leaves
    // them.
    private async Task HeldRemovalsAsync(CretFlowApplication application, Guid flowId)
    {
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow => flow.Pause(PauseReason.RemovalsHeld, _clock.GetUtcNow().UtcDateTime));
        await using var scope = application.Services.CreateAsyncScope();
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var link in await scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Links.Where(link => link.FlowId == flowId).ToListAsync(TestContext.Current.CancellationToken))
        {
            link.Hold(now);
        }

        var details = new AttentionDetails { Reason = RunNotes.RemovalsHeld, Count = 3, Threshold = 20, Action = AttentionActions.RemoveHeld, Actions = [AttentionActions.RemoveHeld, AttentionActions.KeepHeld] };
        await scope.ServiceProvider.GetRequiredService<AttentionItems>().RaiseAsync(AttentionKinds.FlowRemovalsHeld, AttentionSubject.Flow(flowId), details, now, TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // A retry item abandoned at its eighth failure, with the flow's flow.itemFailed item, as the apply step leaves them.
    private async Task AbandonedItemAsync(CretFlowApplication application, Guid flowId)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var now = _clock.GetUtcNow().UtcDateTime;
        var item = RetryItem.Create(Guid.NewGuid(), flowId, "event-1", RetryOperation.Upsert, "synthetic.refused", now, now);
        while (!item.Abandoned)
        {
            item.RecordFailure(RetryOperation.Upsert, "synthetic.refused", now, now);
        }

        scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().RetryItems.Add(item);
        await scope.ServiceProvider.GetRequiredService<FlowFailureAttention>().FailedAsync(item, now, TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // An earlier version of the flow's definition, kept under FlowVersions as a save keeps it.
    private async Task EarlierVersionAsync(CretFlowApplication application, Guid flowId)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        var flow = await database.Flows.AsNoTracking().SingleAsync(candidate => candidate.Id == flowId, TestContext.Current.CancellationToken);
        database.FlowVersions.Add(new FlowVersion(flowId, 0, _clock.GetUtcNow().UtcDateTime.AddDays(-1), flow.DefinitionJson));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task IntoAsync(CretFlowApplication application, Guid flowId, FlowState state)
    {
        if (state is FlowState.Disabled)
        {
            return;
        }

        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow => flow.Enable(_clock.GetUtcNow().UtcDateTime));
        if (state is FlowState.Paused)
        {
            await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow => flow.Pause(PauseReason.GoogleQuota, _clock.GetUtcNow().UtcDateTime));
        }
    }

    // A removal that stopped: the flow in Deleting without a due time, and its attention item, as DeletionRun leaves it.
    private async Task StuckAsync(CretFlowApplication application, Guid flowId)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var flow = (await scope.ServiceProvider.GetRequiredService<IFlowRepository>().FindAsync(flowId, TestContext.Current.CancellationToken))!;
        if (flow.State is not FlowState.Deleting)
        {
            flow.StartDeleting(DeletionChoice.Remove);
        }

        flow.DeletionStuck();
        var details = new AttentionDetails { Reason = "targetReauthorization", Count = 2, Action = AttentionActions.RetryDeletion, Actions = [AttentionActions.RetryDeletion, AttentionActions.KeepRemaining] };
        await scope.ServiceProvider.GetRequiredService<AttentionItems>().RaiseAsync(AttentionKinds.FlowDeletionIncomplete, AttentionSubject.Flow(flowId), details, _clock.GetUtcNow().UtcDateTime, TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<Guid> FailedRunAsync(CretFlowApplication application, Guid flowId, string flowName)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var run = Run.Start(Guid.NewGuid(), flowId, flowName, 1, RunReason.Schedule, _clock.GetUtcNow().UtcDateTime.AddMinutes(-5));
        run.Finish(RunReason.Schedule, "read.TimeoutException", RunOutcome.Failed, TimeSpan.FromSeconds(2), new RunCounts());
        scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Runs.Add(run);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return run.Id;
    }
}
