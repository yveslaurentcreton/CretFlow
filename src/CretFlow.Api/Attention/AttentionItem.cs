namespace CretFlow.Api.Attention;

// Something only the owner can resolve, about one subject. One condition is one item: while it is open, raising the
// same kind for the same subject again updates when it was last seen and what it says, and a partial unique index on
// (kind, subject) among the open items backs that rule. An item is resolved once; resolved items are listed for 30
// days and then deleted.
//
// Several writers change one item: a run, a check, and the answers given on the attention list. Version is the item's
// concurrency token (S-055): a writer that read the item before another writer resolved it, opened it again, deleted it
// or changed what it says loses its save, and decides again on the item as it is stored then.
internal sealed class AttentionItem
{
    public const int KindMaximumLength = 64;

    public static readonly TimeSpan ResolvedRetention = TimeSpan.FromDays(30);

    private AttentionItem()
    {
    }

    public Guid Id { get; private set; }

    // Advanced by the database context with every change of whether the item is open and of what it says. When it was
    // last seen is no part of it: no writer decides on that time, so noting a condition once more leaves the version and
    // costs no other writer its save.
    public long Version { get; private set; }

    public string Kind { get; private set; } = "";

    public string SubjectKind { get; private set; } = "";

    public Guid SubjectId { get; private set; }

    public AttentionSubject Subject => new(SubjectKind, SubjectId);

    public DateTime FirstSeenAt { get; private set; }

    public DateTime LastSeenAt { get; private set; }

    public DateTime? ResolvedAt { get; private set; }

    public AttentionDetails Details { get; private set; } = AttentionDetails.None;

    public bool IsOpen => ResolvedAt is null;

    public static AttentionItem Open(string kind, AttentionSubject subject, AttentionDetails details, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        Kind = kind,
        SubjectKind = subject.Kind,
        SubjectId = subject.Id,
        FirstSeenAt = now,
        LastSeenAt = now,
        Details = details,
    };

    // The condition holds again; null details keep what the item says. Refused once the item is resolved.
    public bool SeeAgain(AttentionDetails? details, DateTime now)
    {
        if (!IsOpen)
        {
            return false;
        }

        LastSeenAt = now > LastSeenAt ? now : LastSeenAt;
        Details = details ?? Details;
        return true;
    }

    // The condition the owner's action resolved has come back without ever clearing, so it is the same condition: the
    // item is open again, last seen now, and keeps when it was first seen (REQ-048). The caller makes sure no other item
    // of its kind and subject is open.
    public void Reopen(DateTime now)
    {
        ResolvedAt = null;
        LastSeenAt = now > LastSeenAt ? now : LastSeenAt;
    }

    public bool Resolve(DateTime now)
    {
        if (!IsOpen)
        {
            return false;
        }

        ResolvedAt = now;
        return true;
    }
}

// What an item is about: a connection today, a flow from M-003 on.
internal readonly record struct AttentionSubject(string Kind, Guid Id)
{
    public const int KindMaximumLength = 32;

    public static AttentionSubject Connection(Guid connectionId) => new(AttentionSubjectKinds.Connection, connectionId);

    public static AttentionSubject Flow(Guid flowId) => new(AttentionSubjectKinds.Flow, flowId);
}

internal static class AttentionSubjectKinds
{
    public const string Connection = "connection";
    public const string Flow = "flow";
}

internal static class AttentionKinds
{
    // A connection in ReauthorizationRequired; resolved when it is Connected again (REQ-010, REQ-053).
    public const string ConnectionReauthorizationRequired = "connection.reauthorizationRequired";

    // A Microsoft 365 Web registration's secret within 30 days of its expiry date, or past it (REQ-012).
    public const string ConnectionSecretExpiresSoon = "connection.secretExpiresSoon";

    // The mass-deletion guard held a run's removals; resolved by "Remove them" or "Keep them" (REQ-028).
    public const string FlowRemovalsHeld = "flow.removalsHeld";

    // Items of a flow abandoned after their eighth failure, one entry each; resolved by retryItems (REQ-042).
    public const string FlowItemFailed = "flow.itemFailed";

    // A flow paused by Google's quotaExceeded; resolved by resumeFlow (REQ-045).
    public const string FlowGoogleUsageLimit = "flow.googleUsageLimit";

    // An active flow without a successful run for three intervals and an hour more (REQ-048, S-039). It has no action:
    // it closes itself once the flow is no longer late, after a successful run, or when the flow is disabled or paused.
    public const string FlowLate = "flow.late";

    // A flow paused because its target calendar is gone in Google (REQ-014). Its action resumeFlow resolves it and tries
    // again; a run that finds the calendar still missing pauses again and reopens this same item.
    public const string FlowTargetCalendarMissing = "flow.targetCalendarMissing";

    // A flow paused because its stored definition cannot run, such as a node type that is gone (S-046). The owner
    // corrects the definition and resumes the flow, which resolves it; a run that still cannot run reopens it.
    public const string FlowDefinitionNotRunnable = "flow.definitionNotRunnable";

    // A flow whose mirrors could not all be removed when it was deleted; resolved by a retry, or by keeping the rest
    // (REQ-018).
    public const string FlowDeletionIncomplete = "flow.deletionIncomplete";

    // The target check left the flow's orphans on the target because they were above the guard's threshold with the
    // run's other removals (S-048). No action: resolved by the next check that no longer finds too many.
    public const string FlowOrphansKept = "flow.orphansKept";
}

// What an item says beyond its kind: the reason and the provider's code and OAuth error value as sent (with the stage
// and the numeric codes, so an explanation read later is the same), a missing scope, the Testing hint, the expiry date
// of a secret, and the action that resolves it. Never content, a credential or a provider's free text.
internal sealed record AttentionDetails
{
    public static readonly AttentionDetails None = new();

    public string? Reason { get; init; }

    public string? ProviderCode { get; init; }

    public string? OAuthError { get; init; }

    public IReadOnlyList<long>? ErrorCodes { get; init; }

    public string? Stage { get; init; }

    public string? Scope { get; init; }

    public bool? TestingHint { get; init; }

    public DateOnly? SecretExpiresOn { get; init; }

    public string? Action { get; init; }

    // Every action that resolves the item, when it has more than one; Action is the first.
    public IReadOnlyList<string>? Actions { get; init; }

    // How many of the subject's things the condition holds: the flow's abandoned items for flow.itemFailed (REQ-042),
    // the removals a run would apply for flow.removalsHeld (REQ-028), the mirrors a stuck deletion left for
    // flow.deletionIncomplete (REQ-018). The item stores the number only, never a list, so its details stay within their
    // limit; the list is built from the subject's own records when it is read.
    public int? Count { get; init; }

    // The guard's threshold that the held removals were above (REQ-028).
    public int? Threshold { get; init; }
}

// The actions that resolve an item, as the API names them.
internal static class AttentionActions
{
    public const string Reauthorize = "reauthorize";
    public const string UpdateSecret = "updateSecret";
    public const string RemoveHeld = "removeHeld";
    public const string KeepHeld = "keepHeld";
    public const string RetryItems = "retryItems";
    public const string ResumeFlow = "resumeFlow";

    // A stuck deletion: try the removal again (POST /api/flows/{id}/deletion/retry), or delete the flow and keep the
    // remaining mirrors (POST /api/flows/{id}/deletion/keep).
    public const string RetryDeletion = "retryDeletion";
    public const string KeepRemaining = "keepRemaining";
}
