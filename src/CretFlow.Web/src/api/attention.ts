import { call, get, nothing, type ApiAnswer } from './connections';
import { sendJson } from './http';

// The open attention items: conditions that need the owner, one item per condition (S-024, S-051), and the actions that
// resolve the flows' items. Every call answers an ApiAnswer, as the connection and flow calls do.

// An action that resolves an item, as the API names it, with the subject it acts on.
export type AttentionAction = { kind: string; connectionId: string | null; flowId: string | null };

// One held removal of flow.removalsHeld: its event's start and the title its run items last recorded, while the title
// retention keeps it.
export type HeldRemoval = { linkId: string; startUtc: string; title: string | null };

// The held removals of one series; seriesId null holds the single events.
export type HeldRemovalGroup = { seriesId: string | null; events: HeldRemoval[] };

// One abandoned item of flow.itemFailed: the code of its last failure and its event's start, when a run knew it.
export type FailedItem = { errorCode: string; eventStartUtc: string | null };

export type AttentionItem = {
  id: string;
  kind: string;
  // label is null for a subject that no longer exists.
  subject: { kind: string; id: string; label: string | null };
  firstSeenAt: string;
  lastSeenAt: string;
  resolvedAt: string | null;
  details: {
    reason: string | null;
    providerCode: string | null;
    providerError: string | null;
    stage: string | null;
    scope: string | null;
    testingHint: boolean;
    secretExpiresOn: string | null;
    // The removals a run would apply (removalsHeld), the abandoned items (itemFailed), the mirrors a stuck deletion
    // left (deletionIncomplete).
    count?: number | null;
    // The guard's threshold that the held removals were above.
    threshold?: number | null;
  };
  explanation: { text: string; action: string | null; guideSection: string | null } | null;
  // The first of actions, kept for the items of M-002.
  action: AttentionAction | null;
  actions?: AttentionAction[];
  failedItems?: FailedItem[] | null;
  heldRemovals?: HeldRemovalGroup[] | null;
  // For an open flow.targetCalendarMissing: the calendar's name and its Google connection (S-046).
  targetCalendar?: TargetCalendar | null;
};

export type TargetCalendar = { name: string | null; connectionId: string | null; connectionLabel: string | null };

export function listOpenAttentionItems(): Promise<ApiAnswer<AttentionItem[]>> {
  return call(
    () => get('/api/attention?state=open'),
    async (response) => ((await response.json()) as { items: AttentionItem[] }).items,
  );
}

// Every action of an item, also for an item that names only its first.
export function actionsOf(item: AttentionItem): AttentionAction[] {
  return item.actions ?? (item.action === null ? [] : [item.action]);
}

// The attention count in the sidebar reads the open items again when a change may have raised or resolved one.
export const attentionChangedEvent = 'cretflow:attention-changed';

export function announceAttentionChanged(): void {
  window.dispatchEvent(new Event(attentionChangedEvent));
}

const flows = '/api/flows';

// "Remove them" waives the guard for the held removals until a run applied them; "Keep them" retires the held links, so
// their events stay on Google and are no longer changed. Either resumes the flow and makes it due now. The request
// names the held links that were shown, by id (S-055): when other links are held by then, the server changes nothing
// and answers 409 heldRemovalsChanged. A flow that is not paused for held removals answers 409 nothingHeld.
export function resolveHeldRemovals(flowId: string, choice: 'remove' | 'keep', linkIds: string[]): Promise<ApiAnswer<void>> {
  return call(() => sendJson('POST', `${flows}/${flowId}/held-removals/${choice}`, { linkIds }), nothing);
}

// The held links an item lists, by id, as the API gave them.
export function heldLinkIds(item: AttentionItem): string[] {
  return (item.heldRemovals ?? []).flatMap((group) => group.events.map((event) => event.linkId));
}

// Tries every abandoned item of the flow again from attempt 0; a flow being deleted answers 409 flowDeleting.
export function retryFailedItems(flowId: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('POST', `${flows}/${flowId}/retry-items/retry`), nothing);
}

// Resumes a flow paused for Google's usage limit or its missing target calendar; any other answers 409 notPaused.
export function resumeFlow(flowId: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('POST', `${flows}/${flowId}/resume`), nothing);
}
