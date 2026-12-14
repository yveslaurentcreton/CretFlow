import type { PauseReason } from '../../api/flows';
import { Icon } from '../../app/Icon';
import { t } from '../../messages/messages';
import { laterOf, laterText, type FlowActionKind, type Later } from './actions';
import { FlowPauseActions } from './FlowPauseActions';
import { flowKinds } from './kinds';
import { useAttentionItems } from './useAttentionItems';

type Props = {
  flowId: string;
  flowName: string;
  flow: { state: string; pauseReason: string | null };
  busy: FlowActionKind | null;
  disabled: boolean;
  onAct: (kind: FlowActionKind, count: number | null, later: Later) => void;
  onGone: () => void;
  onSessionEnded: () => void;
};

// The pause reason whose actions answer each kind, as on the pause notice.
const reasonOfKind: Record<string, PauseReason> = {
  [flowKinds.removalsHeld]: 'removalsHeld',
  [flowKinds.googleUsageLimit]: 'googleQuota',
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
    const held = item.kind === flowKinds.removalsHeld;
    const count = item.details.count ?? 0;
    return (
      <div className="banner warn notice-block flow-pause flow-open-item" role="status" key={item.id}>
        <Icon name={held ? 'shield' : 'clock'} />
        <div className="grow">
          <b>{held ? t('flows.openItem.removalsHeld', { count }) : t('flows.openItem.googleUsageLimit')}</b>
          <p>{laterText(later)}</p>
        </div>
        <FlowPauseActions
          flowId={flowId}
          flowName={flowName}
          reason={reasonOfKind[item.kind]}
          later={later}
          busy={busy}
          disabled={disabled}
          onAct={(kind, shown) => onAct(kind, shown, later)}
          onGone={onGone}
          onSessionEnded={onSessionEnded}
        />
      </div>
    );
  });
}
