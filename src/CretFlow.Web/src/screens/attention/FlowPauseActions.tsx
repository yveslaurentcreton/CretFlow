import { useRef, useState } from 'react';
import type { PauseReason } from '../../api/flows';
import { Icon } from '../../app/Icon';
import { t } from '../../messages/messages';
import type { FlowActionKind, HeldAnswer, HeldRefusal, Later } from './actions';
import { HeldRemovalsDialog, type HeldChoice } from './HeldRemovals';

type Props = {
  flowId: string;
  flowName: string;
  reason: PauseReason | null;
  // The flow does not run for this reason now (disabled, or paused for another): the answer is applied later.
  later?: Later;
  // The action under way, if any.
  busy: FlowActionKind | null;
  disabled: boolean;
  // The owner chose an action, confirmed where it asks first; the flow page sends it and shows its answer. held: for
  // the held removals' two answers, the links the dialog listed. The answer is the refusal the dialog shows itself while
  // it is still open (S-055: other links are held, or a run of the flow is in progress), else null.
  onAct: (kind: FlowActionKind, count: number | null, held?: HeldAnswer) => Promise<HeldRefusal | null>;
  // The held removals were resolved meanwhile.
  onGone: () => void;
  onSessionEnded: () => void;
};

// The actions of a paused flow's notice on the flow page, the same as the attention list's (S-051): "Remove them" and
// "Keep them" for held removals, with the same confirmation, and "Resume" after Google's usage limit or settings that
// could not run (S-046); "Try again" for a
// missing target calendar once another is chosen. Other pauses have no action here.
export function FlowPauseActions({ flowId, flowName, reason, later = null, busy, disabled, onAct, onGone, onSessionEnded }: Props) {
  const [dialog, setDialog] = useState<{ choice: HeldChoice; opener: HTMLElement | null } | null>(null);
  const keep = useRef<HTMLButtonElement>(null);
  const remove = useRef<HTMLButtonElement>(null);
  const spin = (kind: FlowActionKind) => (busy === kind ? <span className="spin" aria-hidden="true" /> : null);

  switch (reason) {
    case 'removalsHeld':
      return (
        <div className="flow-pause-actions">
          <button ref={remove} type="button" className="btn sm" disabled={disabled} onClick={() => setDialog({ choice: 'removeHeld', opener: remove.current })}>
            {spin('removeHeld') ?? <Icon name="trash" size="xs" />}
            {t('attention.action.removeHeld')}
          </button>
          <button ref={keep} type="button" className="btn sm" disabled={disabled} onClick={() => setDialog({ choice: 'keepHeld', opener: keep.current })}>
            {spin('keepHeld')}
            {t('attention.action.keepHeld')}
          </button>
          {dialog === null ? null : (
            <HeldRemovalsDialog
              flowId={flowId}
              flowName={flowName}
              choice={dialog.choice}
              later={later}
              opener={dialog.opener}
              onClose={() => setDialog(null)}
              onGone={onGone}
              onConfirm={async (count, held) => {
                const refusal = await onAct(dialog.choice, count, held);
                if (refusal === null) {
                  setDialog(null);
                }

                return refusal;
              }}
              onSessionEnded={onSessionEnded}
            />
          )}
        </div>
      );
    case 'googleQuota':
    case 'definitionNotRunnable':
    case 'targetCalendarMissing':
      return (
        <button type="button" className="btn sm primary" disabled={disabled} onClick={() => void onAct('resumeFlow', null)}>
          {spin('resumeFlow') ?? <Icon name={reason === 'targetCalendarMissing' ? 'refresh' : 'play'} size="xs" />}
          {t(reason === 'targetCalendarMissing' ? 'flows.pause.tryAgain' : 'attention.action.resumeFlow')}
        </button>
      );
    default:
      return null;
  }
}
