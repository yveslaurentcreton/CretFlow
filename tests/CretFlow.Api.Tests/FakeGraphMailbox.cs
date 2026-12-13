using System.Globalization;

namespace CretFlow.Api.Tests;

// How a round of the fake Graph lists a recurring series. The documentation and the reports of other projects disagree,
// so the trigger's tests run under each.
public enum SeriesShape
{
    // The reports: the master as an item with every property, after the occurrences (so possibly on another page);
    // each plain occurrence as a stub with only id, type, seriesMasterId, start and end; exceptions in full.
    MasterAndStubs,

    // The documentation: no master; every occurrence and exception in full.
    FullOccurrences,

    // One Q&A thread: the master alone.
    MasterOnly,
}

// What an event says besides its id and times. Plainly synthetic by default.
internal sealed record FakeEventDetails
{
    public string Subject { get; init; } = "Contoso review";

    public string? Location { get; init; } = "Contoso office";

    public string ShowAs { get; init; } = "busy";

    public string Sensitivity { get; init; } = "normal";

    public string Response { get; init; } = "accepted";

    public bool IsOrganizer { get; init; }

    public bool ResponseRequested { get; init; } = true;

    public bool IsCancelled { get; init; }

    public bool IsAllDay { get; init; }

    public string OrganizerName { get; init; } = "Robin Sample";

    public string OrganizerAddress { get; init; } = "robin@example.com";

    public int AttendeeCount { get; init; } = 2;

    public bool HideAttendees { get; init; }

    public string? OnlineMeetingJoinUrl { get; init; }

    public string BodyContentType { get; init; } = "html";

    public string BodyContent { get; init; } = "<p>Agenda for Contoso</p>";
}

// One mailbox of the fake Graph: single events, and series as a master with a recurrence, exceptions, cancelled
// occurrences and deleted occurrences. Every change takes the next number of the mailbox's change sequence; a delta
// state remembers the number it was given at, and its next read lists what changed after it. Every list the fake
// answers (a round, its changes, instances, one event) is derived from this one model, so the three series shapes and
// the three reads cannot disagree on an id, a time or a detail. Occurrence ids are stable: the series id and the
// occurrence's number in the series.
internal sealed class FakeGraphMailbox
{
    public const string DefaultCalendar = "Calendar";

    private readonly FakeGraphCalendar _fake;
    private readonly Lock _lock;
    private readonly Dictionary<string, FakeSingle> _singles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeSeries> _series = new(StringComparer.Ordinal);
    private long _sequence;
    private int _counter;

    internal FakeGraphMailbox(FakeGraphCalendar fake, string name, Lock modelLock)
    {
        _fake = fake;
        Name = name;
        _lock = modelLock;
    }

    public string Name { get; }

    internal long Sequence => _sequence;

    // A single event; in another calendar than the default one it is never listed by the calendar view.
    public string Add(string subject, DateTime startUtc, TimeSpan duration, FakeEventDetails? details = null, string? id = null, string calendar = DefaultCalendar)
    {
        lock (_lock)
        {
            id ??= $"event-{++_counter:0000}";
            var change = ++_sequence;
            _singles.Add(id, new FakeSingle
            {
                Id = id,
                Calendar = calendar,
                Start = Utc(startUtc),
                End = Utc(startUtc) + duration,
                Details = (details ?? new FakeEventDetails()) with { Subject = subject },
                ChangedAt = change,
            });
            return id;
        }
    }

    // A series of count occurrences (null: without end), one every interval (default a week) from the first start.
    public string AddSeries(string subject, DateTime firstStartUtc, TimeSpan duration, int? count, TimeSpan? interval = null, FakeEventDetails? details = null, string? id = null)
    {
        lock (_lock)
        {
            id ??= $"series-{++_counter:0000}";
            var change = ++_sequence;
            _series.Add(id, new FakeSeries
            {
                Id = id,
                FirstStart = Utc(firstStartUtc),
                Duration = duration,
                Interval = interval ?? TimeSpan.FromDays(7),
                Count = count,
                Details = (details ?? new FakeEventDetails()) with { Subject = subject },
                CreatedAt = change,
                ChangedAt = change,
            });
            return id;
        }
    }

    public static string OccurrenceId(string seriesId, int index) => $"{seriesId}-occurrence-{index:0000}";

    // A single event or one occurrence to a new start, keeping its duration; for a series, the whole series, so that
    // its first occurrence starts there (exceptions moved on their own keep their time).
    public void Move(string id, DateTime newStartUtc) => Apply(
        id,
        single =>
        {
            var duration = single.End - single.Start;
            single.Start = Utc(newStartUtc);
            single.End = single.Start + duration;
        },
        series => series.FirstStart = Utc(newStartUtc),
        occurrence => occurrence.Start = Utc(newStartUtc));

    public void Rename(string id, string subject) => Change(id, details => details with { Subject = subject });

    // The organizer's cancellation: the copy stays on the calendar with isCancelled set.
    public void Cancel(string id) => Change(id, details => details with { IsCancelled = true });

    public void Decline(string id) => Change(id, details => details with { Response = "declined" });

    public void SetSensitivity(string id, string sensitivity) => Change(id, details => details with { Sensitivity = sensitivity });

    // Any change of the details of a single event, one occurrence (which makes it an exception) or a whole series
    // (which every occurrence inherits, under what its own changes set).
    public void Change(string id, Func<FakeEventDetails, FakeEventDetails> change) => Apply(
        id,
        single => single.Details = change(single.Details),
        series => series.Details = change(series.Details),
        occurrence => occurrence.Changes.Add(change));

    // Gone from the calendar: GET answers 404 afterwards. For an occurrence, the series lists it no longer.
    public void Delete(string id) => Apply(
        id,
        single => single.Deleted = true,
        series => series.Deleted = true,
        occurrence => occurrence.Deleted = true);

    // Immutable ids survive a move between folders of the mailbox; the event changes, its id does not.
    public void MoveToFolder(string id) => Apply(id, _ => { }, _ => { }, _ => { });

    // "This and following" from one occurrence: the old series ends before it, and a new series with new ids starts
    // there (or at newFirstStartUtc), with the change applied to its details. Returns the new series' id.
    public string SplitSeries(string occurrenceId, Func<FakeEventDetails, FakeEventDetails>? change = null, DateTime? newFirstStartUtc = null)
    {
        lock (_lock)
        {
            var (series, index) = FindOccurrence(occurrenceId) ?? throw new InvalidOperationException("SplitSeries needs an occurrence id of a series in the mailbox.");
            var splitStart = series.PatternStart(index);
            var newId = $"series-{++_counter:0000}";
            var changedAt = ++_sequence;
            series.EndIndex = index;
            series.ChangedAt = changedAt;
            series.TruncatedAt = changedAt;
            foreach (var later in series.Overrides.Keys.Where(key => key >= index).ToList())
            {
                series.Overrides.Remove(later);
            }

            _series.Add(newId, new FakeSeries
            {
                Id = newId,
                FirstStart = newFirstStartUtc is { } start ? Utc(start) : splitStart,
                Duration = series.Duration,
                Interval = series.Interval,
                Count = series.Count is { } count ? count - index : null,
                Details = change is null ? series.Details : change(series.Details),
                CreatedAt = changedAt,
                ChangedAt = changedAt,
            });
            return newId;
        }
    }

    // A single event made recurring in Outlook: it keeps its id, which is now the series master's, and its occurrences
    // get new ids. A round that lists no master lists the old id as removed instead.
    public void MakeRecurring(string singleId, int count)
    {
        lock (_lock)
        {
            var single = _singles[singleId];
            var change = ++_sequence;
            _singles.Remove(singleId);
            _series.Add(singleId, new FakeSeries
            {
                Id = singleId,
                FirstStart = single.Start,
                Duration = single.End - single.Start,
                Interval = TimeSpan.FromDays(7),
                Count = count,
                Details = single.Details,
                CreatedAt = change,
                ChangedAt = change,
                WasSingle = true,
            });
        }
    }

    // The ids of the occurrences (and exceptions) of a series that overlap the window, ordered by start.
    public IReadOnlyList<string> OccurrenceIds(string seriesId, DateTime windowStartUtc, DateTime windowEndUtc)
    {
        lock (_lock)
        {
            return [.. Occurrences(_series[seriesId], new FakeWindow(Utc(windowStartUtc), Utc(windowEndUtc)), includeDeleted: false).Select(occurrence => occurrence.Id)];
        }
    }

    // The item lists below are called by the fake under the model's lock.

    internal List<Dictionary<string, object?>> Snapshot(FakeWindow window, SeriesShape shape, bool masterFirst, bool singlesWithoutDetails = false)
    {
        var items = new List<(DateTime Start, Dictionary<string, object?> Item)>();
        var masters = new List<Dictionary<string, object?>>();
        foreach (var single in _singles.Values.Where(single => single.IsListed && window.Overlaps(single.Start, single.End)))
        {
            items.Add((single.Start, singlesWithoutDetails ? Stub(single) : Full(single)));
        }

        foreach (var series in _series.Values.Where(series => !series.Deleted))
        {
            var occurrences = Occurrences(series, window, includeDeleted: false);
            if (occurrences.Count > 0)
            {
                AddSeriesItems(series, occurrences, shape, items, masters, withOccurrences: true);
            }
        }

        List<Dictionary<string, object?>> ordered = [.. items.OrderBy(entry => entry.Start).ThenBy(entry => (string)entry.Item["id"]!, StringComparer.Ordinal).Select(entry => entry.Item)];
        return masterFirst ? [.. masters, .. ordered] : [.. ordered, .. masters];
    }

    // What changed after the given sequence number, as the next delta read lists it. A changed event outside the window
    // is listed under @removed, as Graph does.
    internal List<Dictionary<string, object?>> ChangesSince(long since, FakeWindow window, SeriesShape shape, bool seriesChangeListsOccurrences, bool seriesDeletionRemovesMasterOnly, bool masterFirst, bool singlesWithoutDetails = false)
    {
        var items = new List<(DateTime Start, Dictionary<string, object?> Item)>();
        var masters = new List<Dictionary<string, object?>>();
        foreach (var single in _singles.Values.Where(single => single.Calendar == DefaultCalendar && single.ChangedAt > since))
        {
            items.Add((single.Start, !single.IsListed || !window.Overlaps(single.Start, single.End) ? Removed(single.Id) : singlesWithoutDetails ? Stub(single) : Full(single)));
        }

        foreach (var series in _series.Values.Where(series => series.ChangedAt > since || series.Overrides.Values.Any(occurrence => occurrence.ChangedAt > since)))
        {
            SeriesChanges(series, since, window, shape, seriesChangeListsOccurrences, seriesDeletionRemovesMasterOnly, items, masters);
        }

        List<Dictionary<string, object?>> ordered = [.. items.OrderBy(entry => entry.Start).Select(entry => entry.Item)];
        return masterFirst ? [.. masters, .. ordered] : [.. ordered, .. masters];
    }

    // Every occurrence and exception of a series that overlaps the window, in full; null when the id is no series in
    // the mailbox, or a deleted one.
    internal List<Dictionary<string, object?>>? Instances(string seriesId, FakeWindow window)
    {
        if (!_series.TryGetValue(seriesId, out var series) || series.Deleted)
        {
            return null;
        }

        return [.. Occurrences(series, window, includeDeleted: false).Select(occurrence => Full(series, occurrence))];
    }

    // One event by id, in any calendar of the mailbox: a single event, a master or an occurrence; null when gone.
    internal Dictionary<string, object?>? Event(string id)
    {
        if (_singles.TryGetValue(id, out var single))
        {
            return single.Deleted ? null : Full(single);
        }

        if (_series.TryGetValue(id, out var series))
        {
            return series.Deleted ? null : Master(series);
        }

        if (FindOccurrence(id) is { } found && !found.Series.Deleted && found.Series.Occurrence(found.Index) is { Deleted: false } occurrence)
        {
            return Full(found.Series, occurrence);
        }

        return null;
    }

    private void SeriesChanges(
        FakeSeries series,
        long since,
        FakeWindow window,
        SeriesShape shape,
        bool seriesChangeListsOccurrences,
        bool seriesDeletionRemovesMasterOnly,
        List<(DateTime Start, Dictionary<string, object?> Item)> items,
        List<Dictionary<string, object?>> masters)
    {
        if (series.Deleted)
        {
            if (series.CreatedAt <= since && (shape == SeriesShape.MasterOnly || seriesDeletionRemovesMasterOnly))
            {
                masters.Add(Removed(series.Id));
            }
            else if (series.CreatedAt <= since)
            {
                items.AddRange(Occurrences(series, window, includeDeleted: false).Select(occurrence => (occurrence.Start, Removed(occurrence.Id))));
                masters.Add(Removed(series.Id));
            }

            return;
        }

        var current = Occurrences(series, window, includeDeleted: false);
        if (series.CreatedAt > since)
        {
            if (current.Count > 0)
            {
                AddSeriesItems(series, current, shape, items, masters, withOccurrences: true);
            }

            if (series.WasSingle && shape == SeriesShape.FullOccurrences)
            {
                masters.Add(Removed(series.Id));
            }

            return;
        }

        if (shape == SeriesShape.MasterOnly)
        {
            masters.Add(current.Count > 0 ? Master(series) : Removed(series.Id));
            return;
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        if (series.ChangedAt > since)
        {
            if (series.TruncatedAt > since)
            {
                foreach (var cut in series.CutOccurrences(window))
                {
                    items.Add((cut.Start, Removed(cut.Id)));
                    listed.Add(cut.Id);
                }
            }

            var withOccurrences = shape == SeriesShape.FullOccurrences || seriesChangeListsOccurrences;
            if (current.Count == 0 && shape == SeriesShape.MasterAndStubs)
            {
                masters.Add(Removed(series.Id));
            }
            else
            {
                AddSeriesItems(series, current, shape, items, masters, withOccurrences);
            }

            if (withOccurrences)
            {
                listed.UnionWith(current.Select(occurrence => occurrence.Id));
            }
        }

        foreach (var (index, changed) in series.Overrides.Where(entry => entry.Value.ChangedAt > since))
        {
            var occurrence = series.Occurrence(index);
            if (!listed.Add(occurrence.Id))
            {
                continue;
            }

            var isListed = !changed.Deleted && window.Overlaps(occurrence.Start, occurrence.End);
            items.Add((occurrence.Start, isListed ? Full(series, occurrence) : Removed(occurrence.Id)));
        }
    }

    private void AddSeriesItems(
        FakeSeries series,
        List<FakeOccurrence> occurrences,
        SeriesShape shape,
        List<(DateTime Start, Dictionary<string, object?> Item)> items,
        List<Dictionary<string, object?>> masters,
        bool withOccurrences)
    {
        if (shape != SeriesShape.FullOccurrences)
        {
            masters.Add(Master(series));
        }

        if (shape == SeriesShape.MasterOnly || !withOccurrences)
        {
            return;
        }

        foreach (var occurrence in occurrences)
        {
            var listedInFull = shape == SeriesShape.FullOccurrences || occurrence.IsException;
            items.Add((occurrence.Start, listedInFull ? Full(series, occurrence) : Stub(series, occurrence)));
        }
    }

    private static List<FakeOccurrence> Occurrences(FakeSeries series, FakeWindow window, bool includeDeleted)
    {
        var first = Math.Max(0, (int)Math.Floor((window.Start - series.Duration - series.FirstStart) / series.Interval));
        var last = (int)Math.Ceiling((window.End - series.FirstStart) / series.Interval);
        var candidates = Enumerable.Range(first, Math.Max(0, last - first + 1)).Concat(series.Overrides.Keys).Distinct();
        return [.. candidates
            .Where(series.Exists)
            .Select(series.Occurrence)
            .Where(occurrence => (includeDeleted || !occurrence.Deleted) && window.Overlaps(occurrence.Start, occurrence.End))
            .OrderBy(occurrence => occurrence.Start)
            .ThenBy(occurrence => occurrence.Index)];
    }

    private void Apply(string id, Action<FakeSingle> onSingle, Action<FakeSeries> onSeries, Action<FakeOccurrenceOverride> onOccurrence)
    {
        lock (_lock)
        {
            var change = ++_sequence;
            if (_singles.TryGetValue(id, out var single))
            {
                onSingle(single);
                single.ChangedAt = change;
                return;
            }

            if (_series.TryGetValue(id, out var series))
            {
                onSeries(series);
                series.ChangedAt = change;
                return;
            }

            var (owner, index) = FindOccurrence(id) ?? throw new InvalidOperationException("The fake mailbox has no event with this id.");
            if (!owner.Overrides.TryGetValue(index, out var occurrence))
            {
                occurrence = new FakeOccurrenceOverride();
                owner.Overrides.Add(index, occurrence);
            }

            onOccurrence(occurrence);
            occurrence.ChangedAt = change;
        }
    }

    private (FakeSeries Series, int Index)? FindOccurrence(string id)
    {
        var separator = id.LastIndexOf("-occurrence-", StringComparison.Ordinal);
        if (separator < 0
            || !_series.TryGetValue(id[..separator], out var series)
            || !int.TryParse(id.AsSpan(separator + "-occurrence-".Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || !series.Exists(index))
        {
            return null;
        }

        return (series, index);
    }

    private Dictionary<string, object?> Full(FakeSingle single) =>
        Resource(single.Id, "singleInstance", seriesMasterId: null, single.ChangedAt, single.Start, single.End, single.Details, originalStart: null, recurrence: null);

    private Dictionary<string, object?> Master(FakeSeries series)
    {
        var recurrence = new Dictionary<string, object?>
        {
            ["pattern"] = new Dictionary<string, object?>
            {
                ["type"] = series.Interval.TotalDays % 7 == 0 ? "weekly" : "daily",
                ["interval"] = series.Interval.TotalDays % 7 == 0 ? (int)(series.Interval.TotalDays / 7) : (int)series.Interval.TotalDays,
                ["daysOfWeek"] = new[] { series.FirstStart.DayOfWeek.ToString().ToLowerInvariant() },
            },
            ["range"] = series.LastIndex is { } lastIndex
                ? new Dictionary<string, object?> { ["type"] = "numbered", ["startDate"] = DateOnly(series.FirstStart), ["numberOfOccurrences"] = lastIndex + 1 }
                : new Dictionary<string, object?> { ["type"] = "noEnd", ["startDate"] = DateOnly(series.FirstStart) },
        };
        return Resource(series.Id, "seriesMaster", seriesMasterId: null, series.ChangedAt, series.FirstStart, series.FirstStart + series.Duration, series.Details, originalStart: null, recurrence);
    }

    private Dictionary<string, object?> Full(FakeSeries series, FakeOccurrence occurrence) =>
        Resource(occurrence.Id, occurrence.IsException ? "exception" : "occurrence", series.Id, occurrence.ChangedAt, occurrence.Start, occurrence.End, occurrence.Details, occurrence.OriginalStart, recurrence: null);

    // The stub other projects report for a plain occurrence: nothing beyond these five members.
    private static Dictionary<string, object?> Stub(FakeSeries series, FakeOccurrence occurrence) => new()
    {
        ["id"] = occurrence.Id,
        ["type"] = "occurrence",
        ["seriesMasterId"] = series.Id,
        ["start"] = Time(occurrence.Start),
        ["end"] = Time(occurrence.End),
    };

    private static Dictionary<string, object?> Stub(FakeSingle single) => new()
    {
        ["id"] = single.Id,
        ["type"] = "singleInstance",
        ["start"] = Time(single.Start),
        ["end"] = Time(single.End),
    };

    private static Dictionary<string, object?> Removed(string id) => new()
    {
        ["@odata.type"] = "#microsoft.graph.event",
        ["id"] = id,
        ["@removed"] = new Dictionary<string, object?> { ["reason"] = "deleted" },
    };

    private Dictionary<string, object?> Resource(
        string id,
        string type,
        string? seriesMasterId,
        long changedAt,
        DateTime start,
        DateTime end,
        FakeEventDetails details,
        DateTime? originalStart,
        Dictionary<string, object?>? recurrence)
    {
        var changeKey = $"ck-{changedAt:000000}";
        var resource = new Dictionary<string, object?>
        {
            ["@odata.etag"] = $"W/\"{changeKey}\"",
            ["id"] = id,
            ["changeKey"] = changeKey,
            ["iCalUId"] = $"ical-{id}",
            ["type"] = type,
            ["seriesMasterId"] = seriesMasterId,
            ["subject"] = details.Subject,
            ["isAllDay"] = details.IsAllDay,
            ["showAs"] = details.ShowAs,
            ["sensitivity"] = details.Sensitivity,
            ["isCancelled"] = details.IsCancelled,
            ["isOrganizer"] = details.IsOrganizer,
            ["responseRequested"] = details.ResponseRequested,
            ["responseStatus"] = new Dictionary<string, object?> { ["response"] = details.IsOrganizer ? "organizer" : details.Response, ["time"] = "0001-01-01T00:00:00Z" },
            ["location"] = new Dictionary<string, object?> { ["displayName"] = details.Location ?? "" },
            ["isOnlineMeeting"] = details.OnlineMeetingJoinUrl is not null,
            ["onlineMeeting"] = details.OnlineMeetingJoinUrl is { } joinUrl ? new Dictionary<string, object?> { ["joinUrl"] = joinUrl } : null,
            ["organizer"] = EmailAddress(details.OrganizerName, details.OrganizerAddress),
            ["attendees"] = Enumerable.Range(1, details.AttendeeCount).Select(number => new Dictionary<string, object?>
            {
                ["type"] = "required",
                ["status"] = new Dictionary<string, object?> { ["response"] = "none", ["time"] = "0001-01-01T00:00:00Z" },
                ["emailAddress"] = EmailAddress($"Attendee {number:00}", $"attendee{number:00}@example.com")["emailAddress"],
            }).ToList(),
            ["hideAttendees"] = details.HideAttendees,
            ["start"] = Time(start),
            ["end"] = Time(end),
            ["originalStart"] = originalStart is { } original ? original.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null,
            ["recurrence"] = recurrence,
        };
        if (_fake.SendsBody)
        {
            resource["body"] = new Dictionary<string, object?> { ["contentType"] = details.BodyContentType, ["content"] = details.BodyContent };
        }

        return resource;
    }

    private static Dictionary<string, object?> EmailAddress(string name, string address) =>
        new() { ["emailAddress"] = new Dictionary<string, object?> { ["name"] = name, ["address"] = address } };

    private static Dictionary<string, object?> Time(DateTime value) => new()
    {
        ["dateTime"] = value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        ["timeZone"] = "UTC",
    };

    private static string DateOnly(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private sealed class FakeSingle
    {
        public required string Id { get; init; }

        public required string Calendar { get; init; }

        public required DateTime Start { get; set; }

        public required DateTime End { get; set; }

        public required FakeEventDetails Details { get; set; }

        public bool Deleted { get; set; }

        public long ChangedAt { get; set; }

        public bool IsListed => !Deleted && Calendar == DefaultCalendar;
    }

    private sealed class FakeSeries
    {
        public required string Id { get; init; }

        public required DateTime FirstStart { get; set; }

        public required TimeSpan Duration { get; init; }

        public required TimeSpan Interval { get; init; }

        public required int? Count { get; init; }

        public required FakeEventDetails Details { get; set; }

        public bool Deleted { get; set; }

        // Made from a single event of the same id (MakeRecurring).
        public bool WasSingle { get; init; }

        // Set by a split: occurrences from this number on belong to the new series.
        public int? EndIndex { get; set; }

        public long CreatedAt { get; init; }

        public long ChangedAt { get; set; }

        public long TruncatedAt { get; set; }

        public SortedDictionary<int, FakeOccurrenceOverride> Overrides { get; } = new();

        public int? LastIndex => (Count, EndIndex) switch
        {
            (null, null) => null,
            ({ } count, null) => count - 1,
            (null, { } end) => end - 1,
            ({ } count, { } end) => Math.Min(count, end) - 1,
        };

        public bool Exists(int index) => index >= 0 && (LastIndex is not { } last || index <= last);

        public DateTime PatternStart(int index) => FirstStart + (Interval * index);

        public FakeOccurrence Occurrence(int index)
        {
            Overrides.TryGetValue(index, out var change);
            var originalStart = PatternStart(index);
            var start = change?.Start ?? originalStart;
            var details = change?.Changes.Aggregate(Details, (current, apply) => apply(current)) ?? Details;
            return new FakeOccurrence(
                OccurrenceId(Id, index),
                index,
                originalStart,
                start,
                start + Duration,
                details,
                IsException: change is { Changes.Count: > 0 } || change?.Start is not null,
                Deleted: change?.Deleted == true,
                ChangedAt: Math.Max(ChangedAt, change?.ChangedAt ?? 0));
        }

        // The occurrences a split cut off, as they were in the window.
        public IEnumerable<FakeOccurrence> CutOccurrences(FakeWindow window)
        {
            if (EndIndex is not { } end)
            {
                yield break;
            }

            for (var index = end; Count is null || index < Count; index++)
            {
                var start = PatternStart(index);
                if (start >= window.End)
                {
                    yield break;
                }

                if (window.Overlaps(start, start + Duration))
                {
                    yield return new FakeOccurrence(OccurrenceId(Id, index), index, start, start, start + Duration, Details, IsException: false, Deleted: true, ChangedAt);
                }
            }
        }
    }

    private sealed class FakeOccurrenceOverride
    {
        public DateTime? Start { get; set; }

        public List<Func<FakeEventDetails, FakeEventDetails>> Changes { get; } = [];

        public bool Deleted { get; set; }

        public long ChangedAt { get; set; }
    }

    private sealed record FakeOccurrence(string Id, int Index, DateTime OriginalStart, DateTime Start, DateTime End, FakeEventDetails Details, bool IsException, bool Deleted, long ChangedAt);
}

// A calendar view's window: an event is in it when it overlaps it.
internal readonly record struct FakeWindow(DateTime Start, DateTime End)
{
    public bool Overlaps(DateTime start, DateTime end) => start < End && end > Start;
}
