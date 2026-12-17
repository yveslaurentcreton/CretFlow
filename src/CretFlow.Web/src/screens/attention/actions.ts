import { resolveHeldRemovals, resumeFlow, retryFailedItems } from '../../api/attention';
import type { ApiAnswer, Problem } from '../../api/connections';
import { keepRemainingMirrors, retryDeletion } from '../../api/flows';
import { t, type MessageKey } from '../../messages/messages';

// The actions on a flow that resolve its attention items, shared by the attention list and the flow page's pause notice.
export type FlowActionKind = 'removeHeld' | 'keepHeld' | 'retryItems' | 'resumeFlow' | 'retryDeletion' | 'keepRemaining';

const flowActionKinds: readonly string[] = ['removeHeld', 'keepHeld', 'retryItems', 'resumeFlow', 'retryDeletion', 'keepRemaining'] satisfies FlowActionKind[];

export function isFlowAction(kind: string): kind is FlowActionKind {
  return flowActionKinds.includes(kind);
}

// These ask first: they delete events on Google, or stop CretFlow from changing them, or delete the flow.
export const confirmedActions: ReadonlySet<FlowActionKind> = new Set<FlowActionKind>(['removeHeld', 'keepHeld', 'keepRemaining']);

// The reason of the 409 that says other links are held than the request named: nothing was changed (S-055).
export const heldChangedReason = 'heldRemovalsChanged';

// What the confirmation of held removals gives with its answer: the ids of the links it listed, and whether it is still
// open. While it is, it shows the server's refusal itself; once it is closed, the screen behind it says that nothing was
// changed.
export type HeldAnswer = { linkIds: string[]; dialogOpen: () => boolean };

// The refusals of an answer to held removals that its dialog shows while it is open (S-055): other links are held than
// the ones it listed, or a run of the flow is in progress. Nothing was changed either way.
export type HeldRefusal = 'changed' | 'runInProgress';

// The refusal the dialog that sent the answer shows, or null when it is closed or the refusal is another one.
export function heldRefusalOf(problem: Problem, held: HeldAnswer | undefined): HeldRefusal | null {
  if (held === undefined || !held.dialogOpen()) {
    return null;
  }

  switch (problem.reason) {
    case heldChangedReason:
      return 'changed';
    case 'runInProgress':
      return 'runInProgress';
    default:
      return null;
  }
}

// heldLinks: for "Remove them" and "Keep them", the ids of the held links the dialog listed.
export function sendFlowAction(kind: FlowActionKind, flowId: string, heldLinks: string[] = []): Promise<ApiAnswer<unknown>> {
  switch (kind) {
    case 'removeHeld':
      return resolveHeldRemovals(flowId, 'remove', heldLinks);
    case 'keepHeld':
      return resolveHeldRemovals(flowId, 'keep', heldLinks);
    case 'retryItems':
      return retryFailedItems(flowId);
    case 'resumeFlow':
      return resumeFlow(flowId);
    case 'retryDeletion':
      return retryDeletion(flowId);
    case 'keepRemaining':
      return keepRemainingMirrors(flowId);
  }
}

export const actionLabels: Record<FlowActionKind, MessageKey> = {
  removeHeld: 'attention.action.removeHeld',
  keepHeld: 'attention.action.keepHeld',
  retryItems: 'attention.action.retryItems',
  resumeFlow: 'attention.action.resumeFlow',
  retryDeletion: 'attention.action.retryDeletion',
  keepRemaining: 'attention.action.keepRemaining',
};

export const failedTexts: Record<FlowActionKind, MessageKey> = {
  removeHeld: 'attention.failed.removeHeld',
  keepHeld: 'attention.failed.keepHeld',
  retryItems: 'attention.failed.retryItems',
  resumeFlow: 'attention.failed.resumeFlow',
  retryDeletion: 'attention.failed.retryDeletion',
  keepRemaining: 'attention.failed.keepRemaining',
};

// "Could not {action}. Try again."
export function failedText(kind: FlowActionKind): string {
  return t(failedTexts[kind]);
}

// An open item of a flow can always be answered (S-054): while the flow does not run for the item's own reason (it is
// disabled, or paused for another reason), the answer is taken now and applied when the flow runs again, and the flow
// stays as it is. Later is that state, or null when the flow is paused for this item or active, or unknown.
export type Later = 'disabled' | 'paused' | null;

const pauseOfKind: Record<string, string> = {
  'flow.removalsHeld': 'removalsHeld',
  'flow.googleUsageLimit': 'googleQuota',
  'flow.targetCalendarMissing': 'targetCalendarMissing',
  'flow.definitionNotRunnable': 'definitionNotRunnable',
};

export function laterOf(kind: string, flow: { state: string; pauseReason: string | null } | null | undefined): Later {
  const pause = pauseOfKind[kind];
  if (pause === undefined || flow === null || flow === undefined) {
    return null;
  }

  if (flow.state === 'disabled') {
    return 'disabled';
  }

  return flow.state === 'paused' && flow.pauseReason !== pause ? 'paused' : null;
}

// "The flow is disabled. Your answer is applied when it runs again."
export function laterText(later: Later): string | null {
  return later === null ? null : t(later === 'disabled' ? 'attention.later.disabled' : 'attention.later.paused');
}

// What an action did, once the API accepted it.
export function doneText(kind: FlowActionKind, count: number | null, later: Later = null): string {
  switch (kind) {
    case 'removeHeld':
      if (later !== null) {
        return t(later === 'disabled' ? 'attention.done.removeHeld.disabled' : 'attention.done.removeHeld.paused', { count: count ?? 0 });
      }

      return count === null ? t('attention.done.resumeFlow') : t('attention.done.removeHeld', { count });
    case 'keepHeld':
      if (later !== null) {
        return t(later === 'disabled' ? 'attention.done.keepHeld.disabled' : 'attention.done.keepHeld.paused', { count: count ?? 0 });
      }

      return count === null ? t('attention.done.resumeFlow') : t('attention.done.keepHeld', { count });
    case 'retryItems':
      return t('attention.done.retryItems');
    case 'resumeFlow':
      if (later !== null) {
        return t(later === 'disabled' ? 'attention.done.resumeFlow.disabled' : 'attention.done.resumeFlow.paused');
      }

      return t('attention.done.resumeFlow');
    case 'retryDeletion':
      return t('attention.done.retryDeletion');
    case 'keepRemaining':
      // A removal that stopped with no event left stopped at the flow's stop marker: no event stays.
      return t(count === 0 ? 'attention.done.keepRemaining.marker' : 'attention.done.keepRemaining');
  }
}

const stateNames: Record<string, MessageKey> = {
  disabled: 'flows.stateName.disabled',
  active: 'flows.stateName.active',
  paused: 'flows.stateName.paused',
  deleting: 'flows.stateName.deleting',
};

// A refusal (409) in words: the flow is not in the state the action needs, or it changed at the same moment. flowState
// is the flow's state as the screen knows it, which tells why held removals cannot be decided.
// A flow's state in words: "disabled", "paused", "being deleted".
export function stateName(state: string | null): string {
  const key = state === null ? undefined : stateNames[state];
  return key === undefined ? t('flows.stateName.unknown') : t(key);
}

export function refusalText(problem: Problem, flowState: string | null): string {
  switch (problem.reason) {
    case 'nothingHeld':
      return t('attention.refused.nothingHeld');
    case heldChangedReason:
      return t('attention.refused.heldChanged');
    case 'notPaused':
      return t('attention.refused.notPaused', { state: stateName(problem.state ?? flowState) });
    case 'flowDeleting':
      return t('attention.refused.flowDeleting');
    case 'notDeleting':
      return t('flows.delete.notDeleting');
    case 'runInProgress':
      return t('flows.delete.runInProgress');
    case 'flowChanged':
      return t('attention.refused.flowChanged');
    default:
      return problem.title ?? t('flows.refused.other');
  }
}
