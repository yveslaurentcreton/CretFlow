import { call, get, json, nothing, type ApiAnswer } from './connections';
import { discardBody, sendJson } from './http';

// Typed wrappers for the flow endpoints (S-027, S-021, S-050, S-054): the template, the list, one flow, creating it,
// saving its definition and name, enabling, disabling, "Run now" and deleting it. Every call answers an ApiAnswer, as the connection calls
// do.

export type FlowState = 'disabled' | 'active' | 'paused' | 'deleting';

export type PauseReason =
  | 'removalsHeld'
  | 'googleQuota'
  | 'sourceReauthorization'
  | 'targetReauthorization'
  | 'targetCalendarMissing'
  | 'definitionNotRunnable';

export type DetailLevel = 'busyOnly' | 'titleTimeLocation' | 'full';

// The calendar mirror template's settings, one object by the names the nodes declare, and the flow's guard.
export type TemplateSettings = {
  daysBack: number;
  daysAhead: number;
  intervalMinutes: number;
  detailLevel: DetailLevel;
  marks: { unanswered: string; tentative: string; declined: string };
  mirrorDeclined: boolean;
  privateAppointments: 'mask' | 'skip';
  reminders: 'none' | 'calendarDefault';
  markerEnabled: boolean;
  markerDelayMinutes: number;
  guard: { minimum: number; percent: number };
};

export type FlowTemplate = { key: string; name: string; nodeTypes: string[]; defaults: TemplateSettings };

// Items read so far, and items done of the total the run applies.
export type RunProgress = { read: number; applied: number; total: number };

export type FlowSummary = {
  id: string;
  name: string;
  state: FlowState;
  pauseReason: PauseReason | null;
  pausedAt: string | null;
  sourceConnectionId: string | null;
  sourceConnectionLabel: string | null;
  targetConnectionId: string | null;
  targetConnectionLabel: string | null;
  targetCalendarName: string | null;
  lastRunAt: string | null;
  lastSuccessAt: string | null;
  lastChangeAt: string | null;
  mirroredCount: number;
  unansweredCount: number;
  // Every mirror of the flow, active or retired: what a deletion with "remove" removes, and while the flow is being
  // deleted, what remains.
  linkCount: number;
  // Deleting, and the removal stopped until the owner retries or keeps the rest.
  deletionStuck: boolean;
  late: boolean;
  lastRebaselineAt: string | null;
  running: boolean;
  progress: RunProgress | null;
};

export type FlowNode = {
  id: string;
  type: string;
  connectionId: string | null;
  settings: Record<string, unknown>;
  position: { x: number; y: number };
};

export type FlowDefinition = {
  nodes: FlowNode[];
  edges: { from: string; to: string }[];
  settings: Record<string, unknown>;
};

// One flow: the fields of its entry in the list, from the same read model (S-054), and its definition. Version is the
// definition's version, the one a save gives as expectedVersion. connectionsFixed: the flow has mirrors, so its
// connections and its target calendar cannot change (a save that changes them answers connectionsFixed).
export type Flow = FlowSummary & {
  version: number;
  definition: FlowDefinition;
  definitionSavedAt: string;
  createdAt: string;
  nextDueAt: string | null;
  nextRebaselineAt: string | null;
  connectionsFixed: boolean;
};

export type NewFlow = {
  template: string;
  name: string;
  sourceConnectionId: string;
  targetConnectionId: string;
  settings: TemplateSettings;
};

export type CreatedFlow = { id: string; name: string; state: FlowState; version: number };

export const triggerType = 'microsoft365.calendar.changes';
export const actionType = 'google.calendar.mirror';

const base = '/api/flows';

export function listFlows(): Promise<ApiAnswer<FlowSummary[]>> {
  return call(
    () => get(base),
    async (response) => ((await response.json()) as { flows: FlowSummary[] }).flows,
  );
}

export function getFlow(id: string): Promise<ApiAnswer<Flow>> {
  return call(() => get(`${base}/${id}`), json<Flow>);
}

export function listTemplates(): Promise<ApiAnswer<FlowTemplate[]>> {
  return call(
    () => get('/api/flow-templates'),
    async (response) => ((await response.json()) as { templates: FlowTemplate[] }).templates,
  );
}

// A node type and the JSON Schema of its settings, where the ranges of its numbers and texts are declared.
export type NodeTypeSchema = { key: string; settingsSchema: unknown };

// The node types, and the flow's own settings (the guard's range) as one more entry with the key "flow".
export function listNodeTypes(): Promise<ApiAnswer<NodeTypeSchema[]>> {
  return call(
    () => get('/api/node-types'),
    async (response) => {
      const body = (await response.json()) as { nodeTypes: NodeTypeSchema[]; flowSettings?: { settingsSchema: unknown } | null };
      return body.flowSettings == null ? body.nodeTypes : [...body.nodeTypes, { key: 'flow', settingsSchema: body.flowSettings.settingsSchema }];
    },
  );
}

// The top bar reads the flows again when a screen announces that one was created, enabled or disabled.
export const flowsChangedEvent = 'cretflow:flows-changed';

export function announceFlowsChanged(): void {
  window.dispatchEvent(new Event(flowsChangedEvent));
}

export function createFlow(flow: NewFlow): Promise<ApiAnswer<CreatedFlow>> {
  return call(() => sendJson('POST', base, flow), json<CreatedFlow>);
}

// A name renames the flow in the same save; without one the name stays.
export function saveDefinition(id: string, definition: FlowDefinition, expectedVersion: number, name?: string): Promise<ApiAnswer<{ version: number; name: string }>> {
  return call(() => sendJson('PUT', `${base}/${id}/definition`, name === undefined ? { definition, expectedVersion } : { definition, expectedVersion, name }), json<{ version: number; name: string }>);
}

export function enableFlow(id: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('POST', `${base}/${id}/enable`), nothing);
}

export function disableFlow(id: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('POST', `${base}/${id}/disable`), nothing);
}

export function runNow(id: string): Promise<ApiAnswer<{ startedAt: string }>> {
  return call(() => sendJson('POST', `${base}/${id}/run`), json<{ startedAt: string }>);
}

// What a deletion does with the flow's mirrors on Google.
export type MirrorsChoice = 'remove' | 'keep';

// "keep" answers 204 once the flow is deleted; "remove" answers 202 with the mirrors left to remove, and the flow is
// deleted once they are gone.
// What a delete answered: the removal started with the events it removes (202), or the flow is deleted with its events
// kept (204), and with markerLeft when its stop marker stays on the calendar because the Google connection must be
// signed in again (200, S-039).
export type FlowDeleted = { remaining?: number; markerLeft?: boolean } | null;

async function deleted(response: Response): Promise<FlowDeleted> {
  if (response.status === 202 || response.status === 200) {
    return (await response.json()) as FlowDeleted;
  }

  discardBody(response);
  return null;
}

export function deleteFlow(id: string, mirrors: MirrorsChoice): Promise<ApiAnswer<FlowDeleted>> {
  return call(() => sendJson('DELETE', `${base}/${id}`, { mirrors }), deleted);
}

// A stuck removal is tried again at once.
export function retryDeletion(id: string): Promise<ApiAnswer<{ remaining: number }>> {
  return call(() => sendJson('POST', `${base}/${id}/deletion/retry`), json<{ remaining: number }>);
}

// A flow being deleted is deleted now, and the mirrors that remain stay on Google.
export function keepRemainingMirrors(id: string): Promise<ApiAnswer<FlowDeleted>> {
  return call(() => sendJson('POST', `${base}/${id}/deletion/keep`), deleted);
}
