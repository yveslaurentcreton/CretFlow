import type { AttentionItem } from '../../api/attention';
import type { FlowSummary } from '../../api/flows';
import { needsAttention } from '../flows/parts';

// What needs attention in the top bar (S-051): every open attention item, as the overview lists them, and every flow
// that needs the owner for a reason no open item names yet (late, never checked successfully, or paused without an
// item, as before S-051). A flow that an item is about, or whose re-authorization an open item of its connection asks
// for, is counted once, through its item; such a flow is not healthy either. The top bar shows the two numbers apart
// ("7 open items · 2 flows need attention"), so the open items read as the same number as the sidebar's count on
// Overview and the list's "7 open".
export function attentionSummary(items: AttentionItem[], flows: FlowSummary[]): { count: number; items: number; flows: number; covered: Set<string> } {
  const flowSubjects = new Set(items.filter((item) => item.subject.kind === 'flow').map((item) => item.subject.id.toLowerCase()));
  const connectionSubjects = new Set(items.filter((item) => item.subject.kind === 'connection').map((item) => item.subject.id.toLowerCase()));
  const covered = new Set<string>();
  for (const flow of flows) {
    const id = flow.id.toLowerCase();
    const waitsForConnection =
      (flow.pauseReason === 'sourceReauthorization' && flow.sourceConnectionId !== null && connectionSubjects.has(flow.sourceConnectionId.toLowerCase())) ||
      (flow.pauseReason === 'targetReauthorization' && flow.targetConnectionId !== null && connectionSubjects.has(flow.targetConnectionId.toLowerCase()));
    if (flowSubjects.has(id) || (flow.state === 'paused' && waitsForConnection)) {
      covered.add(flow.id);
    }
  }

  const uncovered = flows.filter((flow) => needsAttention(flow) && !covered.has(flow.id)).length;
  return { count: items.length + uncovered, items: items.length, flows: uncovered, covered };
}
