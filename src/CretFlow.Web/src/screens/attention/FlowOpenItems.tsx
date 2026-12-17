import type { PauseReason } from '../../api/flows';
import { Icon, type IconName } from '../../app/Icon';
import { t, type MessageKey } from '../../messages/messages';
import { laterOf, laterText, type FlowActionKind, type HeldAnswer, type HeldRefusal, type Later } from './actions';
import { FlowPauseActions } from './FlowPauseActions';
import { flowKinds } from './kinds';
import { useAttentionItems } from './useAttentionItems';

type Props = {
  flowId: string;
  flowName: string;
  flow: { state: string; pauseReason: string | null };
  busy: FlowActionKind | null;
  disabled: boolean;
  onAct: (kind: FlowActionKind, count: number | null, later: Later, held?: HeldAnswer) => Promise<HeldRefusal | null>;
  onGone: () => void;
  onSessionEnded: () => void;
};

// The pause reason whose actions answer each kind, as on the pause notice.
const reasonOfKind: Record<string, PauseReason> = {
  [flowKinds.removalsHeld]: 'removalsHeld',
  [flowKinds.googleUsageLimit]: 'googleQuota',
  [flowKinds.targetCalendarMissing]: 'targetCalendarMissing',
  [flowKinds.definitionNotRunnable]: 'definitionNotRunnable',
};

const titles: Record<string, MessageKey> = {
  [flowKinds.removalsHeld]: 'flows.openItem.removalsHeld',
  [flowKinds.googleUsageLimit]: 'flows.openItem.googleUsageLimit',
  [flowKinds.targetCalendarMissing]: 'flows.openItem.targetCalendarMissing',
  [flowKinds.definitionNotRunnable]: 'flows.openItem.definitionNotRunnable',
};

const icons: Record<string, IconName> = {
  [flowKinds.removalsHeld]: 'shield',
  [flowKinds.googleUsageLimit]: 'clock',
  [flowKinds.targetCalendarMissing]: 'calendar',
  [flowKinds.definitionNotRunnable]: 'alert',
};

// The open items of a flow that its pause notice does not show, because the flow is disabled or paused for another
// reason (S-054: an open item of a flow can always be answered). Each says what is open, that the answer is applied
// when the flow runs again, and offers the same actions and confirmation as the attention list. The items are the
// ones the attention list and the sidebar read, so the three agree.
export function FlowOpenItems({ flowId, flowName, flow, busy, disabled, onAct, onGone, onSessionEnded }: Props) {
  const { state } = useAttentionItems(onSessionEnded);
  if (state.kind !== 'loaded' || flow.state === 'deleting') {
    return null;
  }

  const open = state.items
    .filter((item) => item.subject.kind === 'flow' && item.subject.id.toLowerCase() === flowId.toLowerCase() && reasonOfKind[item.kind] !== undefined)
    .map((item) => ({ item, later: laterOf(item.kind, flow) }))
    .filter((entry) => entry.later !== null);

  return open.map(({ item, later }) => {
    const count = item.details.count ?? 0;
    return (
      <div className="banner warn notice-block flow-pause flow-open-item" role="status" key={item.id}>
        <Icon name={icons[item.kind] ?? 'alert'} />
        <div className="grow">
          <b>{t(titles[item.kind] ?? 'flows.openItem.googleUsageLimit', { count })}</b>
          <p>{laterText(later)}</p>
        </div>
        <FlowPauseActions
          flowId={flowId}
          flowName={flowName}
          reason={reasonOfKind[item.kind]}
          later={later}
          busy={busy}
          disabled={disabled}
          onAct={(kind, shown, held) => onAct(kind, shown, later, held)}
          onGone={onGone}
          onSessionEnded={onSessionEnded}
        />
      </div>
    );
  });
}
