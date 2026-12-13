using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// The source the scripted trigger reads: a result per stored cursor, as a provider's delta would answer it. A cursor
// without a script answers an empty batch that keeps the cursor. Shared by an application and its restart, like a fake
// provider.
internal sealed class SyntheticSource
{
    private readonly ConcurrentDictionary<string, Func<TriggerResult>> _byCursor = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<TriggerRequest> _reads = new();
    private readonly ConcurrentQueue<string> _singleReads = new();

    public const string NoCursor = "";

    // Called during a read, before the scripted result is returned, for a test that acts while a run is in progress.
    public Func<TriggerRequest, Task>? DuringRead { get; set; }

    public IReadOnlyList<TriggerRequest> Reads => [.. _reads];

    // Answers the single reads of the retry set by source key; without it every key reads as gone. It may throw.
    public Func<string, SourceItem>? ReadOne { get; set; }

    // The source keys read one by one, in order.
    public IReadOnlyList<string> SingleReads => [.. _singleReads];

    public SourceItem ReadSingle(string sourceKey)
    {
        _singleReads.Enqueue(sourceKey);
        return ReadOne is { } readOne ? readOne(sourceKey) : new SourceRemoval(sourceKey);
    }

    public void Answer(string? cursor, TriggerResult result) => _byCursor[cursor ?? NoCursor] = () => result;

    // A batch from the cursor that leads to the new cursor.
    public void Batch(string? cursor, string newCursor, params SourceItem[] items) =>
        Answer(cursor, new TriggerResult.Read(new TriggerBatch(items, newCursor, false, Window, null)));

    public void Snapshot(string? cursor, string newCursor, SnapshotReason reason, params SourceItem[] items) =>
        Answer(cursor, new TriggerResult.Read(new TriggerBatch(items, newCursor, true, Window, reason)));

    public static readonly SourceWindow Window = new(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 4, 9, 0, 0, 0, DateTimeKind.Utc));

    public async Task<TriggerResult> ReadAsync(TriggerRequest request)
    {
        _reads.Enqueue(request);
        if (DuringRead is { } during)
        {
            await during(request);
        }

        return _byCursor.TryGetValue(request.CursorJson ?? NoCursor, out var result)
            ? result()
            : new TriggerResult.Read(new TriggerBatch([], request.CursorJson ?? "empty", false, Window, null));
    }

    // Plainly synthetic events; tests change what they need.
    public static CalendarEvent Event(string sourceKey, string subject, DateTime startUtc, TimeSpan? length = null) => new()
    {
        SourceKey = sourceKey,
        Subject = subject,
        StartUtc = startUtc,
        EndUtc = startUtc + (length ?? TimeSpan.FromMinutes(30)),
        ShowAs = ShowAs.Busy,
        Sensitivity = Sensitivity.Normal,
        ResponseStatus = ResponseStatus.Organizer,
        IsOrganizer = true,
    };

    public static SourceUpsert Upsert(CalendarEvent calendarEvent) => new(calendarEvent.SourceKey, calendarEvent);

    public static SourceUpsert Upsert(string sourceKey, string subject, DateTime startUtc) => Upsert(Event(sourceKey, subject, startUtc));
}

// The target the recording action writes to: one entry per source key, and every request it received. Unless a test
// scripts another outcome, it answers as the apply table does for a target that accepts every write.
internal sealed class SyntheticTarget
{
    private readonly ConcurrentQueue<ApplyRequest> _requests = new();
    private readonly ConcurrentDictionary<string, LinkEntry> _events = new(StringComparer.Ordinal);
    private int _writes;
    private int _etag;

    // Called before the action answers, with the request and its number (1 for the first); a returned outcome replaces
    // the default answer.
    public Func<ApplyRequest, int, Task<ApplyOutcome?>>? Script { get; set; }

    public IReadOnlyList<ApplyRequest> Requests => [.. _requests];

    public int Writes => Volatile.Read(ref _writes);

    public IReadOnlyDictionary<string, LinkEntry> Events => _events;

    public async Task<ApplyOutcome> ApplyAsync(ApplyRequest request)
    {
        _requests.Enqueue(request);
        if (Script is { } script && await script(request, _requests.Count) is { } scripted)
        {
            return scripted;
        }

        if (request.Event is null)
        {
            _events.TryRemove(request.SourceKey, out _);
            Interlocked.Increment(ref _writes);
            return new ApplyOutcome.Removed();
        }

        var entry = new LinkEntry
        {
            TargetId = request.Link?.TargetId ?? "synthetic" + SyntheticHash.Of(request.FlowId + "|" + request.SourceKey)[..20],
            Generation = request.Link?.Generation ?? 0,
            ContentHash = request.Event.ContentHash,
            Etag = "etag-" + Interlocked.Increment(ref _etag).ToString(CultureInfo.InvariantCulture),
            StartUtc = Utc(request.Event.Start),
            EndUtc = Utc(request.Event.End),
        };
        _events[request.SourceKey] = entry;
        Interlocked.Increment(ref _writes);
        return request.Link is null ? new ApplyOutcome.Created(entry) : new ApplyOutcome.Updated(entry);
    }

    public static DateTime Utc(MirrorTime time) =>
        time.Utc ?? DateTime.SpecifyKind(time.Date!.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
}

internal static class SyntheticHash
{
    public static string Of(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

internal static class SyntheticSettings
{
    public static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement.Clone();

    public static readonly JsonElement Schema = JsonDocument.Parse("""{ "type": "object", "properties": {}, "additionalProperties": false }""").RootElement.Clone();
}

// A trigger whose batches the test scripts through SyntheticSource.
internal sealed class ScriptedTrigger(SyntheticSource source) : ITriggerNode
{
    public const string TypeKey = "synthetic.scriptedTrigger";

    private readonly SyntheticSource _source = source;

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Trigger;

    public string? ConnectionProvider => null;

    public JsonElement SettingsSchema => SyntheticSettings.Schema;

    public JsonElement DefaultSettings => SyntheticSettings.Empty;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => [];

    public async Task<TriggerResult> ReadAsync(TriggerRequest request, INodeRunContext context, CancellationToken cancellationToken)
    {
        var result = await _source.ReadAsync(request);
        if (result is TriggerResult.Read read)
        {
            context.ReportRead(read.Batch.Items.Count);
        }

        return result;
    }

    public Task<SourceItem> ReadOneAsync(Guid connectionId, string sourceKey, INodeRunContext context, CancellationToken cancellationToken) =>
        Task.FromResult(_source.ReadSingle(sourceKey));
}

// Maps an event to its mirror one to one: the subject is the title and the recorded title, the location the location
// and the recorded location, the body the description (which the run must never store), and the response the mark. A
// cancelled event is filtered out. An event with the subject ThrowingSubject makes it throw.
internal sealed class PassThroughProcessor : IProcessorNode
{
    public const string TypeKey = "synthetic.passThrough";

    public const string ThrowingSubject = "Contoso review the shape cannot map";

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Processor;

    public string? ConnectionProvider => null;

    public JsonElement SettingsSchema => SyntheticSettings.Schema;

    public JsonElement DefaultSettings => SyntheticSettings.Empty;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => [];

    public ShapeResult Shape(SourceItem item, JsonElement settings)
    {
        var source = ((SourceUpsert)item).Event;
        if (source.Subject == ThrowingSubject)
        {
            // As a real processor may for an input it cannot map; the message holds content, as a real one may.
            throw new ArgumentOutOfRangeException(nameof(item), $"Cannot shape {source.Subject}.");
        }

        if (source.IsCancelled)
        {
            return new FilteredOut(FilterReason.Cancelled);
        }

        var mark = source.ResponseStatus switch
        {
            ResponseStatus.NotResponded or ResponseStatus.None when source.ResponseRequested && !source.IsOrganizer => MirrorMark.Unanswered,
            ResponseStatus.TentativelyAccepted => MirrorMark.Tentative,
            ResponseStatus.Declined => MirrorMark.Declined,
            _ => MirrorMark.None,
        };
        var title = source.Subject ?? "(no title)";
        var content = string.Join('|', title, source.StartUtc.ToString("O", CultureInfo.InvariantCulture), source.EndUtc.ToString("O", CultureInfo.InvariantCulture), source.LocationDisplayName, source.Body?.Content, mark, source.ResponseStatus);
        return new MirrorEvent
        {
            Title = title,
            Start = MirrorTime.At(source.StartUtc),
            End = MirrorTime.At(source.EndUtc),
            Transparency = Transparency.Opaque,
            Visibility = Visibility.Default,
            Location = source.LocationDisplayName,
            Description = source.Body?.Content,
            Reminders = ReminderMode.None,
            RecordedTitle = source.Subject,
            RecordedLocation = source.LocationDisplayName,
            ResponseState = source.ResponseStatus,
            Mark = mark,
            ContentHash = SyntheticHash.Of(content),
        };
    }
}

// An action that records every request and answers through SyntheticTarget.
internal sealed class RecordingAction(SyntheticTarget target) : IActionNode
{
    public const string TypeKey = "synthetic.recordingAction";

    private readonly SyntheticTarget _target = target;

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Action;

    public string? ConnectionProvider => null;

    public JsonElement SettingsSchema => SyntheticSettings.Schema;

    public JsonElement DefaultSettings => SyntheticSettings.Empty;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => [];

    public Task<ApplyOutcome> ApplyAsync(ApplyRequest request, INodeRunContext context, CancellationToken cancellationToken) => _target.ApplyAsync(request);
}
