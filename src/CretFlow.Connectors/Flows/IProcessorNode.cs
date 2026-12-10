using System.Text.Json;

namespace CretFlow.Connectors.Flows;

// Pure: no I/O, no clock, no database.
public interface IProcessorNode : INodeType
{
    ShapeResult Shape(SourceItem item, JsonElement settings);
}

// A MirrorEvent, or FilteredOut. The two cases below are the only ones.
public abstract record ShapeResult
{
    private protected ShapeResult()
    {
    }
}

public sealed record FilteredOut(FilterReason Reason) : ShapeResult;

public enum FilterReason
{
    Declined,
    Private,
    Cancelled,
}

// The target event as the action writes it. It carries no attendees by design (REQ-035). ContentHash covers every
// mapped field, so an unchanged hash means an unchanged mirror. The recordable fields are what a run item may keep.
public sealed record MirrorEvent : ShapeResult
{
    public required string Title { get; init; }

    public required MirrorTime Start { get; init; }

    // Exclusive, also for all-day events.
    public required MirrorTime End { get; init; }

    public required Transparency Transparency { get; init; }

    public required Visibility Visibility { get; init; }

    public string? Location { get; init; }

    public string? Description { get; init; }

    public string? SourceUrl { get; init; }

    public required ReminderMode Reminders { get; init; }

    public string? RecordedTitle { get; init; }

    public string? RecordedLocation { get; init; }

    public required ResponseStatus ResponseState { get; init; }

    // The mark the title starts with, as the shape decided it (REQ-029, REQ-030); the run stores it on the link for the
    // count of unanswered invitations, which ResponseState alone cannot give.
    public required MirrorMark Mark { get; init; }

    public required string ContentHash { get; init; }

    // Names the type only: a mirror's content never reaches a log or an exception message.
    public override string ToString() => nameof(MirrorEvent);
}

// A UTC instant for a timed event, or a date for an all-day event; exactly one of the two is set.
public sealed record MirrorTime
{
    private MirrorTime(DateTime? utc, DateOnly? date)
    {
        Utc = utc;
        Date = date;
    }

    public DateTime? Utc { get; }

    public DateOnly? Date { get; }

    public bool IsDate => Date is not null;

    public static MirrorTime At(DateTime utc) =>
        utc.Kind == DateTimeKind.Utc ? new MirrorTime(utc, null) : throw new ArgumentException("The time must be in UTC.", nameof(utc));

    public static MirrorTime On(DateOnly date) => new(null, date);
}

// The response mark a mirror's title carries: none, or the configured mark for an unanswered invitation, a tentative
// acceptance or a declined meeting.
public enum MirrorMark
{
    None,
    Unanswered,
    Tentative,
    Declined,
}

public enum Transparency
{
    Opaque,
    Transparent,
}

public enum Visibility
{
    Default,
    Private,
}

public enum ReminderMode
{
    None,
    CalendarDefault,
}
