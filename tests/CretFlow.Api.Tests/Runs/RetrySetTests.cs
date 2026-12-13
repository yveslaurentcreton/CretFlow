using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Tests.Runs;

// The retry set (REQ-042): a failed item is read again from the source with backoff, until it is applied, its event is
// gone, or its eighth failure abandons it and asks the owner, who can have it tried again.
public sealed class RetrySetTests : IDisposable
{
    private static readonly TimeSpan[] Backoffs = [.. new[] { 1, 2, 4, 8, 16, 32, 60, 60 }.Select(minutes => TimeSpan.FromMinutes(minutes))];

    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // REQ-042, second scenario.
    [Fact]
    public async Task Retry_SourceEventChangedMeanwhile_ReadsItAgainAndAppliesTheChange()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Target.Script = (_, number) => Task.FromResult<ApplyOutcome?>(number == 1 ? new ApplyOutcome.Failed("target.unavailable") : null);
        await _world.RunAsync(flowId);
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning, moved", RunWorld.At(14, 11));
        await _world.RunAsync(flowId);
        var readsBeforeDue = _world.Source.SingleReads.Count;
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(0, readsBeforeDue);
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.Equal(["event-1"], _world.Source.SingleReads);
        var request = _world.Target.Requests[^1];
        Assert.Equal(("event-1", "Contoso planning, moved"), (request.SourceKey, request.Event!.Title));
        Assert.Equal(RunWorld.At(14, 11), Assert.Single(await _world.LinksAsync(flowId)).StartUtc);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        var run = (await _world.RunsAsync(flowId)).Single(run => run.Id == result.RunId);
        Assert.Equal((RunReason.Retry, 1), (run.Reason, run.Counts.Read));
    }

    // REQ-042, fourth scenario.
    [Fact]
    public async Task Retry_SourceEventDeletedMeanwhile_RemovesTheMirrorAndLeavesTheRetrySet()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Contoso planning, moved", RunWorld.At(14, 11)));
        await _world.RunAsync(flowId);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("target.unavailable"));
        await _world.RunAsync(flowId);
        Assert.Single(await _world.RetryItemsAsync(flowId));
        _world.Target.Script = null;
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        var removal = _world.Target.Requests[^1];
        Assert.Equal(("event-1", (MirrorEvent?)null), (removal.SourceKey, removal.Event));
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Empty(_world.Target.Events);
    }

    // The backoff over eight failures, and REQ-042's third scenario: the eighth failure abandons the item, one attention
    // item names the flow, the code and the event's date, and only the owner's retry has it tried again, at once.
    [Fact]
    public async Task Retry_EightFailures_BackOffThenAbandonTheItemWithOneAttentionItemUntilTheOwnerRetries()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));

        // Act
        var backoffs = new List<TimeSpan>();
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            var now = _world.Clock.GetUtcNow().UtcDateTime;
            await _world.RunAsync(flowId);
            var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
            Assert.Equal((attempt, attempt == RetryItem.MaximumAttempts), (retry.Attempts, retry.Abandoned));
            backoffs.Add(retry.NextAttemptAt - now);
            _world.Clock.Advance(retry.NextAttemptAt - _world.Clock.GetUtcNow().UtcDateTime);
        }

        _world.Clock.Advance(TimeSpan.FromHours(3));
        await _world.RunAsync(flowId);
        var readsWhileAbandoned = _world.Source.SingleReads.Count;
        var open = await OpenItemsAsync(browser);
        var retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");
        var dueAfterRetry = (await _world.FlowAsync(flowId)).NextDueAt;
        var reset = Assert.Single(await _world.RetryItemsAsync(flowId));
        var nowAfterRetry = _world.Clock.GetUtcNow().UtcDateTime;
        _world.Target.Script = null;
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(Backoffs, backoffs);
        Assert.Equal(RetryItem.MaximumAttempts - 1, readsWhileAbandoned);
        var item = Assert.Single(open);
        Assert.Equal(AttentionKinds.FlowItemFailed, item.GetProperty("kind").GetString());
        Assert.Equal(("flow", flowId), (item.GetProperty("subject").GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        var failed = Assert.Single(item.GetProperty("failedItems").EnumerateArray());
        Assert.Equal(("google.503", RunWorld.At(14, 10)), (failed.GetProperty("errorCode").GetString(), failed.GetProperty("eventStartUtc").GetDateTime().ToUniversalTime()));
        Assert.Equal(1, item.GetProperty("details").GetProperty("count").GetInt32());
        Assert.Equal(AttentionActions.RetryItems, item.GetProperty("action").GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.NoContent, retried);
        Assert.Equal(nowAfterRetry, dueAfterRetry);
        Assert.Equal((0, false, nowAfterRetry), (reset.Attempts, reset.Abandoned, reset.NextAttemptAt));
        Assert.Equal(RetryItem.MaximumAttempts, _world.Source.SingleReads.Count);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Single(await _world.LinksAsync(flowId));
        Assert.Empty(await OpenItemsAsync(browser));
    }

    // An item a processor throws for is retried like a failed apply, and its eighth failure abandons it with a code that
    // names the step and the exception's type, never its message.
    [Fact]
    public async Task Retry_ProcessorThrowsEveryTime_RetriesWhileTheRestIsAppliedAndAbandonsTheItemAtTheEighthFailure()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", PassThroughProcessor.ThrowingSubject, RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-2", "Northwind Traders call", RunWorld.At(15, 9)));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, PassThroughProcessor.ThrowingSubject, RunWorld.At(14, 12));

        // Act
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
            _world.Clock.Advance(retry.NextAttemptAt - _world.Clock.GetUtcNow().UtcDateTime);
        }

        // Assert
        Assert.Equal(["event-2"], (await _world.LinksAsync(flowId)).Select(link => link.SourceKey));
        var abandoned = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal((RetryItem.MaximumAttempts, true, "shape.ArgumentOutOfRangeException"), (abandoned.Attempts, abandoned.Abandoned, abandoned.LastErrorCode));
        Assert.Equal((DateTime?)RunWorld.At(14, 12), abandoned.EventStartUtc);
        var item = Assert.Single(await AttentionAsync(flowId));
        Assert.Equal(1, item.Details.Count);
        Assert.DoesNotContain(PassThroughProcessor.ThrowingSubject, JsonSerializer.Serialize(item.Details), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Retry_ReadOneThrowsForOneOfTwoDueItems_CountsItsFailedAttemptAndRetriesTheOther()
    {
        // Arrange
        const string message = "Fabrikam review could not be read";
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("target.unavailable"));
        await _world.RunAsync(flowId);
        _world.Target.Script = null;
        _world.Source.ReadOne = key => key == "event-1"
            ? throw new InvalidOperationException(message)
            : SyntheticSource.Upsert(key, "Fabrikam review", RunWorld.At(14, 12));
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.FailedItems, result.Outcome);
        Assert.Equal(["event-2"], (await _world.LinksAsync(flowId)).Select(link => link.SourceKey));
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal(("event-1", 2, RetryOperation.Read, "retry.InvalidOperationException"), (retry.SourceKey, retry.Attempts, retry.Operation, retry.LastErrorCode));
        var failed = Assert.Single(await _world.ItemsAsync(result.RunId), item => item.Action == RunItemAction.Failed);
        Assert.Equal(("source", "retry.InvalidOperationException"), (failed.NodeId, failed.ErrorCode));
        Assert.DoesNotContain(_world.Application.Logs.Entries, entry => entry.Message.Contains(message, StringComparison.Ordinal) || entry.Exception?.Message.Contains(message, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Retry_KeyAlsoInTheBatch_IsNotReadAgainSinceTheBatchIsNewer()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Contoso planning, from the batch", RunWorld.At(14, 10)));
        _world.Target.Script = (_, number) => Task.FromResult<ApplyOutcome?>(number == 1 ? new ApplyOutcome.Failed("target.unavailable") : null);
        await _world.RunAsync(flowId);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Empty(_world.Source.SingleReads);
        Assert.Equal("Contoso planning, from the batch", _world.Target.Requests[^1].Event!.Title);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
    }

    [Fact]
    public async Task Retry_SixtyDueItems_ReadsFiftyInOneRunAndTheRestInTheNext()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var keys = Enumerable.Range(1, 60).Select(number => $"event-{number:D2}").ToList();
        _world.Source.Batch(null, "cursor-1", [.. keys.Select(key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10)))]);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("target.unavailable"));
        await _world.RunAsync(flowId);
        _world.Target.Script = null;
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10));
        _world.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        await _world.RunAsync(flowId);
        var afterFirst = _world.Source.SingleReads.Count;
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(RetryStep.MaximumPerRun, afterFirst);
        Assert.Equal(keys, _world.Source.SingleReads.Order(StringComparer.Ordinal));
        Assert.Empty(await _world.RetryItemsAsync(flowId));
    }

    // Every failure counts, whatever its reason: an item that fails differently each time is abandoned at its eighth
    // failure, and the list shows the code of the last one.
    [Fact]
    public async Task Retry_DifferentFailureEachTime_CountsEveryFailureAndListsTheLastCode()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        string[] codes = ["google.503", "google.400.invalid", "apply.HttpRequestException", "google.unavailable"];
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10));
        _world.Target.Script = (_, number) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed(codes[(number - 1) % codes.Length]));

        // Act
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        // Assert
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal((RetryItem.MaximumAttempts, true, codes[^1]), (retry.Attempts, retry.Abandoned, retry.LastErrorCode));
        var item = Assert.Single(await OpenItemsAsync(browser));
        Assert.Equal(codes[^1], Assert.Single(item.GetProperty("failedItems").EnumerateArray()).GetProperty("errorCode").GetString());
    }

    // Over the limit of a run, the items due longest go first, so newer failures never keep an older one waiting.
    [Fact]
    public async Task Retry_MoreDueThanTheLimit_ReadsTheItemsDueLongestFirst()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var older = Enumerable.Range(1, 10).Select(number => $"older-{number:D2}").ToList();
        var newer = Enumerable.Range(1, RetryStep.MaximumPerRun).Select(number => $"newer-{number:D2}").ToList();
        _world.Source.Batch(null, "cursor-1", [.. older.Select(key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10)))]);
        _world.Source.Batch("cursor-1", "cursor-2", [.. newer.Select(key => SyntheticSource.Upsert(key, "Fabrikam review", RunWorld.At(14, 12)))]);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("target.unavailable"));
        await _world.RunAsync(flowId);
        _world.Clock.Advance(TimeSpan.FromSeconds(30));
        await _world.RunAsync(flowId);
        _world.Target.Script = null;
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10));
        _world.Clock.Advance(TimeSpan.FromMinutes(2));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(RetryStep.MaximumPerRun, _world.Source.SingleReads.Count);
        Assert.Subset(_world.Source.SingleReads.ToHashSet(), older.ToHashSet());
    }

    // An abandoned item that the batch brings again and that is applied leaves the retry set and the flow's item, which
    // is resolved with its last entry.
    [Fact]
    public async Task Retry_AbandonedItemAppliedFromALaterBatch_ResolvesTheFlowsItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.Single(await AttentionAsync(flowId));
        _world.Target.Script = null;
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Contoso planning, moved", RunWorld.At(14, 11)));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Empty(await AttentionAsync(flowId));
    }

    // The declared limit of an attention item's stored details (2,000 characters) holds however many items are abandoned:
    // the item stores their number, and the list builds one entry per abandoned item from the retry set when it is read.
    [Fact]
    public async Task Retry_ThirtyItemsAbandoned_StoresTheirNumberWithinTheDetailsLimitAndListsEachFromTheRetrySet()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        var keys = Enumerable.Range(1, 30).Select(number => $"event-{number:D2}").ToList();
        _world.Source.Batch(null, "cursor-1", [.. keys.Select((key, index) => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 0, index)))]);
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 0, keys.IndexOf(key)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.400.invalid"));
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        _world.Target.Script = null;
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(keys[0], "Contoso planning", RunWorld.At(14, 0)));

        // Act
        var whenAllAbandoned = await StoredDetailsLengthsAsync(flowId);
        var listedWhenAllAbandoned = Assert.Single(await OpenItemsAsync(browser));
        await _world.RunAsync(flowId);
        var listedAfterOneApplied = Assert.Single(await OpenItemsAsync(browser));

        // Assert
        Assert.InRange(Assert.Single(whenAllAbandoned), 1, 2000);
        Assert.Equal(30, listedWhenAllAbandoned.GetProperty("details").GetProperty("count").GetInt32());
        var entries = listedWhenAllAbandoned.GetProperty("failedItems").EnumerateArray().ToList();
        Assert.Equal(
            [.. keys.Select((_, index) => ("google.400.invalid", RunWorld.At(14, 0, index)))],
            entries.Select(entry => (entry.GetProperty("errorCode").GetString(), entry.GetProperty("eventStartUtc").GetDateTime().ToUniversalTime())));
        Assert.Equal(29, listedAfterOneApplied.GetProperty("details").GetProperty("count").GetInt32());
        Assert.Equal(29, listedAfterOneApplied.GetProperty("failedItems").GetArrayLength());
    }

    private Task<List<int>> StoredDetailsLengthsAsync(Guid flowId) =>
        _world.ReadAsync(database => database.Database
            .SqlQuery<int>($"SELECT length(\"Details\") AS \"Value\" FROM \"AttentionItems\" WHERE \"SubjectId\" = {flowId}")
            .ToListAsync());

    // Open attention items of the flow, read from the database.
    private Task<List<AttentionItem>> AttentionAsync(Guid flowId) =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking()
            .Where(item => item.ResolvedAt == null && item.SubjectKind == AttentionSubjectKinds.Flow && item.SubjectId == flowId)
            .ToListAsync());

    private static async Task<List<JsonElement>> OpenItemsAsync(Browser browser) =>
        [.. (await FlowManagementSeed.GetAsync(browser, "/api/attention")).GetProperty("items").EnumerateArray()];
}
