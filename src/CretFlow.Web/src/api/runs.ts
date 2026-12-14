import { call, get, json, type ApiAnswer } from './connections';

// Typed wrappers for the activity history (S-028): the runs newest first, one run with its items, the search by title
// and the history of one appointment. Times are UTC; the screen shows them in the browser's time zone. A title, and the
// title and location values of changed fields, are personal data: they are shown on the activity screen and go nowhere
// else, not into an address, the console or the browser's storage.

export type RunReason = 'schedule' | 'runNow' | 'rebaseline' | 'retry';

// The recorded outcome; "interrupted" for a run that recorded none, "running" for the run of a flow still in progress.
export type RunOutcome = 'succeeded' | 'failedItems' | 'held' | 'paused' | 'throttled' | 'failed' | 'interrupted' | 'running';

export type RunItemAction = 'created' | 'updated' | 'removed' | 'retired' | 'recreated' | 'skipped' | 'failed';

export type RunCounts = {
  read: number;
  created: number;
  updated: number;
  removed: number;
  retired: number;
  recreated: number;
  skipped: number;
  failed: number;
};

// Outcome is null for a node the run did not reach.
export type RunNode = { nodeId: string; position: number; counts: RunCounts; durationMilliseconds: number; outcome: RunOutcome | null };

// Field is time, title, location or responseState. Time is an ISO 8601 interval in UTC ("…Z/…Z"), or of dates for an
// all-day event. Before null with beforeKept true: there was no value (a creation, a location added). beforeKept
// false: the value before was not kept. After null on a title or location: the value was not kept.
export type RunItemField = { field: 'time' | 'title' | 'location' | 'responseState'; before: string | null; after: string | null; beforeKept: boolean };

export type RunItem = {
  id: string;
  runId: string;
  position: number;
  recordedAt: string;
  action: RunItemAction;
  linkId: string | null;
  nodeId: string;
  title: string | null;
  eventStart: string | null;
  errorCode: string | null;
  // Why the item happened when it was not the source's own change (S-048): editedInGoogle, deletedInGoogle or orphan.
  note: string | null;
  fields: RunItemField[];
};

export type Run = {
  id: string;
  flowId: string;
  flowName: string;
  flowVersion: number;
  reason: RunReason;
  note: string | null;
  startedAt: string;
  durationMilliseconds: number | null;
  outcome: RunOutcome;
  counts: RunCounts;
  nodes: RunNode[];
};

// Items are on a run entry only when the list is filtered by the outcome "failed": that run's failed items.
export type RunEntry = Run & { kind: 'run'; items: RunItem[] | null };

// The succeeded runs of one flow in one UTC hour that changed, skipped and failed nothing.
export type QuietEntry = { kind: 'quiet'; flowId: string; flowName: string; hourStart: string; runs: number; lastRunAt: string };

export type HistoryEntry = RunEntry | QuietEntry;

export type RunPage = { entries: HistoryEntry[]; next: string | null };

export type RunWithItems = Run & { items: RunItem[] };

export type LinkState = 'active' | 'retired' | 'removed';

export type LinkHistory = { linkId: string; flowId: string; linkState: LinkState; targetEventId: string | null; items: RunItem[] };

export type SearchMatch = { flowId: string; flowName: string; item: RunItem };

export type RunFilter = { flowId?: string | null; outcome?: 'failed' | null; before?: string | null; limit?: number };

export const searchMaximumLength = 200;

// The search answers at most this many matches, the newest.
export const searchMaximumResults = 100;

export function listRuns(filter: RunFilter = {}): Promise<ApiAnswer<RunPage>> {
  const query = new URLSearchParams();
  if (filter.flowId) {
    query.set('flowId', filter.flowId);
  }

  if (filter.outcome) {
    query.set('outcome', filter.outcome);
  }

  if (filter.before) {
    query.set('before', filter.before);
  }

  if (filter.limit !== undefined) {
    query.set('limit', String(filter.limit));
  }

  const text = query.toString();
  return call(() => get(text === '' ? '/api/runs' : `/api/runs?${text}`), json<RunPage>);
}

export function getRun(id: string): Promise<ApiAnswer<RunWithItems>> {
  return call(() => get(`/api/runs/${encodeURIComponent(id)}`), json<RunWithItems>);
}

// The text goes to the server in the query, as the endpoint asks; the screen keeps it out of the page's own address.
export function searchRuns(text: string): Promise<ApiAnswer<SearchMatch[]>> {
  return call(
    () => get(`/api/runs/search?${new URLSearchParams({ q: text }).toString()}`),
    async (response) => ((await response.json()) as { items: SearchMatch[] }).items,
  );
}

export function getLinkHistory(linkId: string): Promise<ApiAnswer<LinkHistory>> {
  return call(() => get(`/api/links/${encodeURIComponent(linkId)}/history`), json<LinkHistory>);
}
