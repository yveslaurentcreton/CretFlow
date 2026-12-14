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

export function sendFlowAction(kind: FlowActionKind, flowId: string): Promise<ApiAnswer<unknown>> {
  switch (kind) {
    case 'removeHeld':
      return resolveHeldRemovals(flowId, 'remove');
    case 'keepHeld':
      return resolveHeldRemovals(flowId, 'keep');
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

// What an action did, once the API accepted it.
export function doneText(kind: FlowActionKind, count: number | null): string {
  switch (kind) {
    case 'removeHeld':
      return count === null ? t('attention.done.resumeFlow') : t('attention.done.removeHeld', { count });
    case 'keepHeld':
      return count === null ? t('attention.done.resumeFlow') : t('attention.done.keepHeld', { count });
    case 'retryItems':
      return t('attention.done.retryItems');
    case 'resumeFlow':
      return t('attention.done.resumeFlow');
    case 'retryDeletion':
      return t('attention.done.retryDeletion');
    case 'keepRemaining':
      return t('attention.done.keepRemaining');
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
      return flowState === 'disabled' ? t('attention.refused.nothingHeld.disabled') : t('attention.refused.nothingHeld');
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
