using System.Net;
using System.Text.Json;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// The activity history API (REQ-049) over runs of the real shape processor.
public sealed class ActivityHistoryTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // REQ-049, first scenario, the API half.
    [Fact]
    public async Task List_RunThatCreatedTwoUpdatedOneAndFailedOne_ShowsThoseCountsAndTheRunHasTheFourItems()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-c", "Contoso weekly sync", RunWorld.At(14, 10)));
        _world.Source.Batch(
            "cursor-1",
            "cursor-2",
            SyntheticSource.Upsert("event-a", "Fabrikam kickoff", RunWorld.At(15, 9)),
            SyntheticSource.Upsert("event-b", "Northwind Traders review", RunWorld.At(16, 9)),
            SyntheticSource.Upsert("event-c", "Contoso weekly sync", RunWorld.At(14, 11)),
            SyntheticSource.Upsert("event-d", "Contoso planning", RunWorld.At(17, 9)));
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(request.SourceKey == "event-d" ? new ApplyOutcome.Failed("badRequest") : null);
        await _world.RunAsync(flowId);
        var runId = (await _world.RunAsync(flowId)).RunId();
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var entries = await HistoryApi.EntriesAsync(browser);
        var run = await HistoryApi.GetAsync(browser, $"/api/runs/{runId}");

        // Assert
        Assert.Equal(["run", "run"], entries.Select(entry => entry.GetProperty("kind").GetString()));
        var listed = entries[0];
        Assert.Equal(runId, listed.GetProperty("id").GetGuid());
        Assert.Equal((flowId, "Contoso mirror", 1L, "schedule", "failedItems"), (listed.GetProperty("flowId").GetGuid(), listed.GetProperty("flowName").GetString(), listed.GetProperty("flowVersion").GetInt64(), listed.GetProperty("reason").GetString(), listed.GetProperty("outcome").GetString()));
        var counts = listed.GetProperty("counts");
        Assert.Equal((4, 2, 1, 1), (counts.GetProperty("read").GetInt32(), counts.GetProperty("created").GetInt32(), counts.GetProperty("updated").GetInt32(), counts.GetProperty("failed").GetInt32()));
        Assert.Equal(["source", "shape", "target"], HistoryApi.Strings(listed.GetProperty("nodes"), "nodeId"));
        Assert.Equal(1, listed.GetProperty("nodes")[2].GetProperty("counts").GetProperty("failed").GetInt32());
        Assert.True(listed.GetProperty("durationMilliseconds").GetInt64() >= 0);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("items").ValueKind);
        Assert.Equal(["created", "created", "updated", "failed"], HistoryApi.Strings(run.GetProperty("items"), "action"));
        Assert.Equal(["Fabrikam kickoff", "Northwind Traders review", "Contoso weekly sync", "Contoso planning"], HistoryApi.Strings(run.GetProperty("items"), "title"));
        var failed = run.GetProperty("items")[3];
        Assert.Equal(("badRequest", "target"), (failed.GetProperty("errorCode").GetString(), failed.GetProperty("nodeId").GetString()));
        var moved = run.GetProperty("items")[2];
        Assert.Equal(JsonValueKind.String, moved.GetProperty("linkId").ValueKind);
        var time = Assert.Single(moved.GetProperty("fields").EnumerateArray());
        Assert.Equal(("time", "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z", "2026-12-14T11:00:00Z/2026-12-14T11:30:00Z"), (time.GetProperty("field").GetString(), time.GetProperty("before").GetString(), time.GetProperty("after").GetString()));
        Assert.Equal("2026-12-14T11:00:00Z", moved.GetProperty("eventStart").GetString());
    }

    // REQ-049, second scenario, the API half.
    [Fact]
    public async Task List_ThirtyRunsInOneHourWithoutChanges_AreOneFoldedEntryForThatHour()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)));
        var changed = (await _world.RunAsync(flowId)).RunId();
        for (var run = 0; run < 30; run++)
        {
            await _world.RunAsync(flowId);
        }

        _world.Clock.Advance(TimeSpan.FromHours(1));
        await _world.RunAsync(flowId);
        await _world.RunAsync(flowId);
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var entries = await HistoryApi.EntriesAsync(browser);

        // Assert
        Assert.Equal(["quiet", "quiet", "run"], entries.Select(entry => entry.GetProperty("kind").GetString()));
        var later = entries[0];
        Assert.Equal((flowId, "2026-12-10T10:00:00Z", 2), (later.GetProperty("flowId").GetGuid(), later.GetProperty("hourStart").GetString(), later.GetProperty("runs").GetInt32()));
        var folded = entries[1];
        Assert.Equal(("2026-12-10T09:00:00Z", 30, "2026-12-10T09:00:30Z"), (folded.GetProperty("hourStart").GetString(), folded.GetProperty("runs").GetInt32(), folded.GetProperty("lastRunAt").GetString()));
        Assert.Equal("Contoso mirror", folded.GetProperty("flowName").GetString());
        Assert.Equal(changed, entries[2].GetProperty("id").GetGuid());
    }

    // REQ-049, third scenario, the API half.
    [Fact]
    public async Task List_FilteredByFlowAndOutcomeFailed_ReturnsOnlyThatFlowsRunsWithTheirFailedItems()
    {
        // Arrange
        var contoso = await ShapedFlow.ActiveAsync(_world, "Contoso mirror");
        var fabrikam = await ShapedFlow.ActiveAsync(_world, "Fabrikam mirror");
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)),
            SyntheticSource.Upsert("event-3", "Contoso retro", RunWorld.At(16, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-4", "Contoso demo", RunWorld.At(17, 10)));
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(request.SourceKey is "event-2" or "event-3" ? new ApplyOutcome.Failed("badRequest") : null);
        var failedRun = (await _world.RunAsync(contoso)).RunId();
        await _world.RunAsync(fabrikam);
        _world.Target.Script = null;
        await _world.RunAsync(contoso);
        await _world.RunAsync(fabrikam);
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var entries = await HistoryApi.EntriesAsync(browser, $"?flowId={contoso}&outcome=failed");

        // Assert
        var entry = Assert.Single(entries);
        Assert.Equal((failedRun, contoso), (entry.GetProperty("id").GetGuid(), entry.GetProperty("flowId").GetGuid()));
        Assert.Equal(["failed", "failed"], HistoryApi.Strings(entry.GetProperty("items"), "action"));
        Assert.Equal(["Contoso planning", "Contoso retro"], HistoryApi.Strings(entry.GetProperty("items"), "title"));
        Assert.Equal(4, (await HistoryApi.EntriesAsync(browser)).Count);
        Assert.Equal(2, (await HistoryApi.EntriesAsync(browser, $"?flowId={contoso}")).Count);
    }

    [Fact]
    public async Task List_FilteredByOutcomeFailed_ListsARunThatCouldNotReadItsBatch()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Answer(null, new TriggerResult.Failed("unavailable"));
        var runId = (await _world.RunAsync(flowId)).RunId();
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var entries = await HistoryApi.EntriesAsync(browser, "?outcome=failed");

        // Assert
        var entry = Assert.Single(entries);
        Assert.Equal((runId, "failed", "unavailable"), (entry.GetProperty("id").GetGuid(), entry.GetProperty("outcome").GetString(), entry.GetProperty("note").GetString()));
        Assert.Empty(entry.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task List_MoreRunsThanTheLimit_PagesWithTheBeforeCursorWithoutLosingOrRepeatingARun()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var runs = new List<Guid>();
        for (var number = 1; number <= 5; number++)
        {
            var cursor = number == 1 ? null : $"cursor-{number - 1}";
            _world.Source.Batch(cursor, $"cursor-{number}", SyntheticSource.Upsert($"event-{number}", "Contoso weekly sync", RunWorld.At(14, 10)));
            runs.Add((await _world.RunAsync(flowId)).RunId());
        }

        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var first = await HistoryApi.GetAsync(browser, "/api/runs?limit=2");
        var second = await HistoryApi.GetAsync(browser, $"/api/runs?limit=2&before={Uri.EscapeDataString(first.GetProperty("next").GetString()!)}");
        var third = await HistoryApi.GetAsync(browser, $"/api/runs?limit=2&before={Uri.EscapeDataString(second.GetProperty("next").GetString()!)}");

        // Assert
        var listed = new[] { first, second, third }.SelectMany(page => page.GetProperty("entries").EnumerateArray()).Select(entry => entry.GetProperty("id").GetGuid());
        Assert.Equal(Enumerable.Reverse(runs), listed);
        Assert.Equal(JsonValueKind.Null, third.GetProperty("next").ValueKind);
    }

    // A quiet hour on a full page takes in the rest of that hour's quiet runs read before the next new entry, so the
    // next page starts after them and loses or repeats none.
    [Fact]
    public async Task List_QuietRunsOfAnHourAtTheEndOfAFullPage_JoinTheirEntryAndTheNextPageStartsAfterThem()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)));
        var first = (await _world.RunAsync(flowId)).RunId();
        for (var run = 0; run < 3; run++)
        {
            await _world.RunAsync(flowId);
        }

        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)));
        var second = (await _world.RunAsync(flowId)).RunId();
        await _world.RunAsync(flowId);
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var page = await HistoryApi.GetAsync(browser, "/api/runs?limit=2");
        var next = await HistoryApi.GetAsync(browser, $"/api/runs?limit=2&before={Uri.EscapeDataString(page.GetProperty("next").GetString()!)}");

        // Assert
        var entries = page.GetProperty("entries");
        Assert.Equal(["quiet", "run"], HistoryApi.Strings(entries, "kind"));
        Assert.Equal((4, "2026-12-10T09:00:05Z"), (entries[0].GetProperty("runs").GetInt32(), entries[0].GetProperty("lastRunAt").GetString()));
        Assert.Equal(second, entries[1].GetProperty("id").GetGuid());
        Assert.Equal("2026-12-10T09:00:01Z", page.GetProperty("next").GetString());
        Assert.Equal(first, Assert.Single(next.GetProperty("entries").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("next").ValueKind);
    }

    // Runs that started at the same instant as the page's last one are taken into that page, since the cursor is a time
    // and the next page starts strictly before it.
    [Fact]
    public async Task List_RunsStartedAtTheSameInstantAtThePageEnd_AreAllOnThatPage()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var runs = new List<Guid>();
        for (var number = 1; number <= 3; number++)
        {
            var cursor = number == 1 ? null : $"cursor-{number - 1}";
            _world.Source.Batch(cursor, $"cursor-{number}", SyntheticSource.Upsert($"event-{number}", "Contoso weekly sync", RunWorld.At(14, 10)));
            runs.Add((await _world.RunAsync(flowId)).RunId());
        }

        var startedAt = RunWorld.Start.UtcDateTime.AddMinutes(5);
        await _world.ReadAsync(database => database.Runs.ExecuteUpdateAsync(setters => setters.SetProperty(run => run.StartedAt, startedAt), TestContext.Current.CancellationToken));
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var page = await HistoryApi.GetAsync(browser, "/api/runs?limit=1");

        // Assert
        Assert.Equal(runs.Order(), page.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("id").GetGuid()).Order());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }

    // The cursor is any time in ISO 8601: an offset counts, a time before every run gives an empty last page, one after
    // all of them the first page.
    [Theory]
    [InlineData("2026-12-10T10:00:01+01:00", 1)]
    [InlineData("2026-12-10T09:00:00.5Z", 1)]
    [InlineData("0001-01-01T00:00:00Z", 0)]
    [InlineData("9999-12-31T23:59:59Z", 2)]
    public async Task List_BeforeAnyTime_ListsTheRunsThatStartedBeforeIt(string before, int expected)
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)));
        var first = (await _world.RunAsync(flowId)).RunId();
        await _world.RunAsync(flowId);
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var page = await HistoryApi.GetAsync(browser, "/api/runs?before=" + Uri.EscapeDataString(before));

        // Assert
        var entries = page.GetProperty("entries");
        Assert.Equal(expected, entries.GetArrayLength());
        if (expected == 1)
        {
            Assert.Equal(first, entries[0].GetProperty("id").GetGuid());
        }

        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
    }

    [Theory]
    [InlineData("?limit=0", "limit")]
    [InlineData("?limit=101", "limit")]
    [InlineData("?outcome=broken", "outcome")]
    [InlineData("?before=yesterday", "before")]
    [InlineData("?before=0001-01-01T00:00:00%2B01:00", "before")]
    [InlineData("?before=9999-12-31T23:59:59-01:00", "before")]
    [InlineData("?outcome=Failed", "outcome")]
    public async Task List_InvalidQuery_Answers400NamingTheParameter(string query, string parameter)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/runs" + query);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(parameter, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    // Added in the review of S-052: the answers hold titles and locations, and the search's address its text; the
    // browser and a proxy keep none of them.
    [Theory]
    [InlineData("/api/runs")]
    [InlineData("/api/runs/search?q=Contoso")]
    [InlineData("/api/runs/00000000-0000-0000-0000-000000000201")]
    [InlineData("/api/links/00000000-0000-0000-0000-000000000301/history")]
    public async Task History_AnyAnswer_IsNotStored(string address)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, address);

        // Assert
        Assert.True(response.Headers.CacheControl?.NoStore, $"{address} answers {response.StatusCode} without no-store.");
    }

    [Fact]
    public async Task Get_RunThatDoesNotExist_Answers404()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, $"/api/runs/{Guid.NewGuid()}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    // Added 2026-12-10 after the review of S-044.
    [Fact]
    public async Task List_StopAfterTheOwnerDisabledTheFlow_ShowsAPausedRunWhileTheFlowStaysDisabled()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)));
        _world.Target.Script = async (_, number) =>
        {
            if (number == 1)
            {
                await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
                return null;
            }

            return new ApplyOutcome.Stop(StopReason.TargetCalendarMissing);
        };
        var runId = (await _world.RunAsync(flowId)).RunId();
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var entry = Assert.Single(await HistoryApi.EntriesAsync(browser));
        var run = await HistoryApi.GetAsync(browser, $"/api/runs/{runId}");

        // Assert
        Assert.Equal(("paused", "targetCalendarMissing"), (entry.GetProperty("outcome").GetString(), entry.GetProperty("note").GetString()));
        Assert.Equal("paused", run.GetProperty("outcome").GetString());
        Assert.Equal(FlowState.Disabled, (await _world.FlowAsync(flowId)).State);
    }

    // Added 2026-12-10 after the review of S-044.
    [Fact]
    public async Task List_RunWithoutAnOutcome_IsInterruptedAndRunningWhileItsFlowsRunIsInProgress()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)),
            SyntheticSource.Upsert("event-3", "Contoso retro", RunWorld.At(16, 10)));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        string? duringTheRun = null;
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                duringTheRun = Assert.Single(await HistoryApi.EntriesAsync(browser)).GetProperty("outcome").GetString();
                await stopping.CancelAsync();
            }

            return null;
        };

        // Act
        var runId = (await _world.RunUntilStoppedAsync(flowId, RunReason.Schedule, stopping.Token)).RunId();
        var entry = Assert.Single(await HistoryApi.EntriesAsync(browser));
        var run = await HistoryApi.GetAsync(browser, $"/api/runs/{runId}");
        var interrupted = Assert.Single(await HistoryApi.EntriesAsync(browser, "?outcome=interrupted"));

        // Assert
        Assert.Equal("running", duringTheRun);
        Assert.Equal((runId, "interrupted"), (entry.GetProperty("id").GetGuid(), entry.GetProperty("outcome").GetString()));
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("durationMilliseconds").ValueKind);
        Assert.Equal("interrupted", run.GetProperty("outcome").GetString());
        Assert.Equal(runId, interrupted.GetProperty("id").GetGuid());
    }

    // S-052: the running window. While a newer run of the flow has stored nothing yet, the older interrupted run is the
    // flow's newest stored run; it stays interrupted, and the newer run is running once it is stored.
    [Fact]
    public async Task List_InterruptedRunWhileANewerRunOfItsFlowHasStoredNothingYet_IsInterrupted()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)),
            SyntheticSource.Upsert("event-3", "Contoso retro", RunWorld.At(16, 10)),
            SyntheticSource.Upsert("event-4", "Contoso review", RunWorld.At(17, 10)));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                await stopping.CancelAsync();
            }

            return null;
        };
        var interruptedId = (await _world.RunUntilStoppedAsync(flowId, RunReason.Schedule, stopping.Token)).RunId();
        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        List<(Guid Id, string? Outcome)>? beforeItsFirstSave = null;
        List<(Guid Id, string? Outcome)>? afterItsFirstSave = null;
        string? interruptedRunBeforeItsFirstSave = null;
        var calls = 0;
        _world.Target.Script = async (_, _) =>
        {
            var entries = (await HistoryApi.EntriesAsync(browser)).Select(entry => (entry.GetProperty("id").GetGuid(), entry.GetProperty("outcome").GetString())).ToList();
            if (++calls == 1)
            {
                beforeItsFirstSave = entries;
                interruptedRunBeforeItsFirstSave = (await HistoryApi.GetAsync(browser, $"/api/runs/{interruptedId}")).GetProperty("outcome").GetString();
            }
            else if (calls == 2)
            {
                afterItsFirstSave = entries;
            }

            return null;
        };

        // Act
        var newerId = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal([(interruptedId, "interrupted")], beforeItsFirstSave);
        Assert.Equal("interrupted", interruptedRunBeforeItsFirstSave);
        Assert.Equal([(newerId, "running"), (interruptedId, "interrupted")], afterItsFirstSave);
    }

    // S-052 with S-050: a flow claimed in the run progress by something other than a run (the removal of a deleted
    // flow's mirrors) shows no run as running.
    [Fact]
    public async Task List_InterruptedRunWhileItsFlowIsClaimedWithoutARun_IsInterrupted()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso weekly sync", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Contoso planning", RunWorld.At(15, 10)),
            SyntheticSource.Upsert("event-3", "Contoso retro", RunWorld.At(16, 10)));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                await stopping.CancelAsync();
            }

            return null;
        };
        var runId = (await _world.RunUntilStoppedAsync(flowId, RunReason.Schedule, stopping.Token)).RunId();
        var progress = _world.Application.Services.GetRequiredService<RunProgress>();
        Assert.True(progress.TryStart(flowId));

        try
        {
            // Act
            var entry = Assert.Single(await HistoryApi.EntriesAsync(browser));
            var run = await HistoryApi.GetAsync(browser, $"/api/runs/{runId}");

            // Assert
            Assert.Equal((runId, "interrupted"), (entry.GetProperty("id").GetGuid(), entry.GetProperty("outcome").GetString()));
            Assert.Equal("interrupted", run.GetProperty("outcome").GetString());
        }
        finally
        {
            progress.Finish(flowId);
        }
    }
}
