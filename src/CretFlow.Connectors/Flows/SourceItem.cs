namespace CretFlow.Connectors.Flows;

// What a trigger read for one source key. The three cases below are the only ones.
public abstract record SourceItem
{
    private protected SourceItem(string sourceKey) => SourceKey = sourceKey;

    public string SourceKey { get; }
}

public sealed record SourceUpsert(string SourceKey, CalendarEvent Event) : SourceItem(SourceKey);

// Confirmed deleted or cancelled at the source.
public sealed record SourceRemoval(string SourceKey) : SourceItem(SourceKey);

// A confirmation read that failed; the item goes to the retry set with the code.
public sealed record SourceUnreadable(string SourceKey, string ErrorCode) : SourceItem(SourceKey);
