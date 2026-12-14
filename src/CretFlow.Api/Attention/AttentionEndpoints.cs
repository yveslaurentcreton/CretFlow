using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Attention;

internal static class AttentionEndpoints
{
    public static IEndpointRouteBuilder MapAttentionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/attention", ListAsync);
        return endpoints;
    }

    // state is open (the default) or resolved: the items resolved in the last 30 days.
    private static async Task<Results<Ok<ListAttentionItemsResponse>, ValidationProblem>> ListAsync(string? state, ListAttentionItems listAttentionItems, CancellationToken cancellationToken)
    {
        AttentionItemState? parsed = state switch
        {
            null or "open" => AttentionItemState.Open,
            "resolved" => AttentionItemState.Resolved,
            _ => null,
        };
        if (parsed is not { } itemState)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["state"] = ["The state is open or resolved."] });
        }

        var items = await listAttentionItems.ExecuteAsync(itemState, cancellationToken);
        return TypedResults.Ok(new ListAttentionItemsResponse([.. items.Select(item => item.ToResponse())]));
    }

    private static ListAttentionItemsResponse.Item ToResponse(this DescribedAttentionItem described)
    {
        var item = described.Item;
        var details = item.Details;
        return new ListAttentionItemsResponse.Item
        {
            Id = item.Id,
            Kind = item.Kind,
            Subject = new ListAttentionItemsResponse.Subject(item.SubjectKind, item.SubjectId, described.Description?.SubjectName),
            FirstSeenAt = item.FirstSeenAt,
            LastSeenAt = item.LastSeenAt,
            ResolvedAt = item.ResolvedAt,
            Details = new ListAttentionItemsResponse.ItemDetails
            {
                Reason = details.Reason,
                ProviderCode = details.ProviderCode,
                ProviderError = details.OAuthError,
                Stage = details.Stage,
                Scope = details.Scope,
                TestingHint = details.TestingHint ?? false,
                SecretExpiresOn = details.SecretExpiresOn,
                Count = details.Count,
                Threshold = details.Threshold,
            },
            Explanation = described.Description is { Explanation: { } explanation } description
                ? new ListAttentionItemsResponse.ProviderExplanation(explanation, description.ExplanationAction, description.GuideSection)
                : null,
            Action = details.Action is { } action ? Action(item, action) : null,
            Actions = [.. (details.Actions ?? (details.Action is { } only ? [only] : [])).Select(action => Action(item, action))],
            FailedItems = described.Description?.FailedItems?.Select(failed => new ListAttentionItemsResponse.FailedItem(failed.ErrorCode, failed.EventStartUtc)).ToList(),
            HeldRemovals = described.Description?.HeldRemovals,
            TargetCalendar = described.Description?.TargetCalendar,
        };
    }

    private static ListAttentionItemsResponse.ItemAction Action(AttentionItem item, string action) => new(
        action,
        item.SubjectKind == AttentionSubjectKinds.Connection ? item.SubjectId : null,
        item.SubjectKind == AttentionSubjectKinds.Flow ? item.SubjectId : null);
}

// What the Overview lists. Details hold codes and dates, never content, a credential or a provider's description.
internal sealed record ListAttentionItemsResponse(IReadOnlyList<ListAttentionItemsResponse.Item> Items)
{
    internal sealed record Item
    {
        public required Guid Id { get; init; }

        public required string Kind { get; init; }

        public required Subject Subject { get; init; }

        public required DateTime FirstSeenAt { get; init; }

        public required DateTime LastSeenAt { get; init; }

        public required DateTime? ResolvedAt { get; init; }

        public required ItemDetails Details { get; init; }

        public required ProviderExplanation? Explanation { get; init; }

        public required ItemAction? Action { get; init; }

        // Every action that resolves the item; Action is the first.
        public required IReadOnlyList<ItemAction> Actions { get; init; }

        // For flow.itemFailed while it is open: each abandoned item, built from the retry set when the list is read.
        public IReadOnlyList<FailedItem>? FailedItems { get; init; }

        // For flow.removalsHeld while it is open: the held links by series, with their starts and recorded titles.
        public IReadOnlyList<HeldRemovalGroup>? HeldRemovals { get; init; }

        // For flow.targetCalendarMissing while it is open: the calendar's name and the Google connection.
        public TargetCalendar? TargetCalendar { get; init; }
    }

    internal sealed record Subject(string Kind, Guid Id, string? Label);

    internal sealed record ItemDetails
    {
        public required string? Reason { get; init; }

        public required string? ProviderCode { get; init; }

        public required string? ProviderError { get; init; }

        public required string? Stage { get; init; }

        public required string? Scope { get; init; }

        public required bool TestingHint { get; init; }

        public required DateOnly? SecretExpiresOn { get; init; }

        public int? Count { get; init; }

        public int? Threshold { get; init; }
    }

    internal sealed record FailedItem(string ErrorCode, DateTime? EventStartUtc);

    internal sealed record ProviderExplanation(string Text, string? Action, string? GuideSection);

    internal sealed record ItemAction(string Kind, Guid? ConnectionId, Guid? FlowId);
}
