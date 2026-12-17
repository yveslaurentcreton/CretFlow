import { useEffect, useId, useRef, useState, type MouseEvent } from 'react';
import { announceAttentionChanged, heldLinkIds, listOpenAttentionItems, type AttentionItem, type HeldRemovalGroup } from '../../api/attention';
import { Dialog } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t, type MessageKey } from '../../messages/messages';
import type { HeldAnswer, HeldRefusal, Later } from './actions';
import { FailedNotice, LoadingLine } from '../flows/parts';

// The removals the mass-deletion guard holds (REQ-028): the events grouped by series as the API gives them, and the
// dialog that confirms "Remove them" or "Keep them".

export const removalsHeldKind = 'flow.removalsHeld';

const eventFormat = new Intl.DateTimeFormat('en-GB', { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
const eventFormatWithYear = new Intl.DateTimeFormat('en-GB', { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit' });

// An event's start in the browser's time zone, with the year only when it is not this year's.
export function formatEventStart(start: string, now: Date = new Date()): string {
  const value = new Date(start);
  return (value.getFullYear() === now.getFullYear() ? eventFormat : eventFormatWithYear).format(value);
}

export function heldCount(groups: HeldRemovalGroup[]): number {
  return groups.reduce((sum, group) => sum + group.events.length, 0);
}

// The events: a series as one block with its title and the dates of its occurrences, the single events last.
export function HeldEventList({ groups }: { groups: HeldRemovalGroup[] }) {
  if (heldCount(groups) === 0) {
    return <p className="small muted">{t('attention.events.none')}</p>;
  }

  return (
    <ul className="held-groups">
      {groups.map((group) => {
        const heading = group.events.find((event) => event.title !== null)?.title ?? null;
        const single = group.seriesId === null;
        return (
          <li className="held-group" key={group.seriesId ?? 'single'}>
            <div className="held-group-head">
              {single ? <b>{t('attention.events.single')}</b> : heading === null ? <b className="muted">{t('attention.events.noTitle')}</b> : <b>{heading}</b>}
              {single ? null : (
                <span className="muted">{group.events.length === 1 ? t('attention.events.seriesOne') : t('attention.events.series', { count: group.events.length })}</span>
              )}
            </div>
            <ul className={single ? 'held-events' : 'held-events held-dates'}>
              {group.events.map((event) => (
                <li key={event.linkId}>
                  <time dateTime={event.startUtc}>{formatEventStart(event.startUtc)}</time>
                  {single || (event.title !== null && event.title !== heading) ? (
                    event.title === null ? (
                      <span className="muted">{t('attention.events.noTitle')}</span>
                    ) : (
                      <span className="held-title">{event.title}</span>
                    )
                  ) : null}
                </li>
              ))}
            </ul>
          </li>
        );
      })}
    </ul>
  );
}

export type HeldChoice = 'removeHeld' | 'keepHeld';

type Read = { kind: 'loading' } | { kind: 'ready'; item: AttentionItem } | { kind: 'gone' } | { kind: 'failed' };

type DialogProps = {
  flowId: string;
  // The flow does not run for its held removals (disabled, or paused for another reason): the choice is applied when it
  // runs again, and the dialog says so.
  later?: Later;
  flowName: string;
  choice: HeldChoice;
  opener: HTMLElement | null;
  onClose: () => void;
  // The owner confirmed: the caller sends the request, which names the held links the dialog listed, and shows its
  // answer. count is the number the dialog named. The answer is the refusal the dialog shows while it is still open
  // (S-055): other links are held, and it shows the events as they are now; or a run of the flow is in progress, and it
  // says so and keeps what was shown. For any other answer the caller closes the dialog.
  onConfirm: (count: number, held: HeldAnswer) => Promise<HeldRefusal | null>;
  // The item was resolved meanwhile.
  onGone: () => void;
  onSessionEnded: () => void;
};

// The held links, by id: what "Remove them" approves and what "Keep them" retires.
function heldIds(item: AttentionItem): string {
  return heldLinkIds(item)
    .map((id) => id.toLowerCase())
    .sort()
    .join(' ');
}

// "Remove {count} events from Google?" or "Keep {count} events on Google?", with the events read fresh when it opens,
// what the choice does and how to choose the other one. Neither a stray Enter nor a double click confirms: the focus
// starts on Cancel, the second click of a double click is ignored, and removing needs a ticked box as well. The count
// is the number of listed events, the links the request acts on. Right before it sends, the dialog reads the item once
// more: when the held events changed meanwhile (another run held a different set), it shows the new ones and sends
// nothing until the owner confirms again; when the item is gone, it says so. The request names the listed links, and
// the server compares them with the links held when it takes the request (S-055): when it answers that others are
// held, the dialog reads once more and shows them the same way; when it answers that a run of the flow is in progress,
// the dialog says so and keeps the events and the tick, to be confirmed again once the run has ended.
export function HeldRemovalsDialog({ flowId, flowName, choice, later = null, opener, onClose, onConfirm, onGone, onSessionEnded }: DialogProps) {
  const [read, setRead] = useState<Read>({ kind: 'loading' });
  const [checked, setChecked] = useState(false);
  const [missing, setMissing] = useState(false);
  const [reading, setReading] = useState(false);
  const [changed, setChanged] = useState(false);
  const [runInProgress, setRunInProgress] = useState(false);
  const [checking, setChecking] = useState(false);
  const checkingNow = useRef(false);
  const mounted = useRef(true);
  const focusAfterRender = useFocusAfterRender();
  const id = useId();

  const load = () =>
    listOpenAttentionItems().then((answer) => {
      if (!mounted.current) {
        return;
      }

      setReading(false);
      if (answer.kind === 'ok') {
        const item = answer.value.find((candidate) => candidate.kind === removalsHeldKind && candidate.subject.id.toLowerCase() === flowId.toLowerCase());
        setRead(item === undefined ? { kind: 'gone' } : { kind: 'ready', item });
      } else if (answer.kind === 'signed-out') {
        onSessionEnded();
      } else {
        setRead({ kind: 'failed' });
      }
    });

  const retry = () => {
    setReading(true);
    void load();
  };

  useEffect(() => {
    mounted.current = true;
    void load();
    return () => {
      mounted.current = false;
    };
    // Read once, when the dialog opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const groups = read.kind === 'ready' ? (read.item.heldRemovals ?? []) : [];
  const count = read.kind === 'ready' ? heldCount(groups) : 0;
  const listed = count > 0;
  const threshold = read.kind === 'ready' ? (read.item.details.threshold ?? null) : null;
  const remove = choice === 'removeHeld';

  const confirm = async (event: MouseEvent<HTMLButtonElement>) => {
    // The second click of a double click, which may have opened this dialog, and a click while the check runs.
    if (event.detail > 1 || read.kind !== 'ready' || !listed || checkingNow.current) {
      return;
    }

    if (remove && !checked) {
      setMissing(true);
      focusAfterRender(() => document.getElementById(`${id}-check`));
      return;
    }

    checkingNow.current = true;
    setChecking(true);
    setRunInProgress(false);
    try {
      const shown = read.item;
      const fresh = await readNow();
      if (fresh === null) {
        return;
      }

      if (heldIds(fresh) !== heldIds(shown)) {
        showChanged(fresh);
        return;
      }

      // The caller closes the dialog unless the server refused in a way the dialog shows itself.
      const refusal = await onConfirm(count, { linkIds: heldLinkIds(shown), dialogOpen: () => mounted.current });
      if (refusal === 'changed' && mounted.current) {
        const held = await readNow();
        if (held !== null) {
          showChanged(held);
        }
      } else if (refusal === 'runInProgress' && mounted.current) {
        // The same events, the tick kept and the focus on the confirmation: confirmed again once the run has ended.
        setRunInProgress(true);
      }
    } finally {
      checkingNow.current = false;
      if (mounted.current) {
        setChecking(false);
      }
    }
  };

  // The flow's item as it is now; null when it is gone, the read failed or the session ended, which the dialog shows.
  const readNow = async (): Promise<AttentionItem | null> => {
    const answer = await listOpenAttentionItems();
    if (!mounted.current) {
      return null;
    }

    if (answer.kind === 'signed-out') {
      onSessionEnded();
      return null;
    }

    if (answer.kind !== 'ok') {
      setRead({ kind: 'failed' });
      return null;
    }

    const item = answer.value.find((candidate) => candidate.kind === removalsHeldKind && candidate.subject.id.toLowerCase() === flowId.toLowerCase());
    if (item === undefined) {
      setRead({ kind: 'gone' });
      return null;
    }

    return item;
  };

  // Other events are held than the dialog listed: it lists them, and nothing is sent until they are confirmed.
  const showChanged = (item: AttentionItem) => {
    setRead({ kind: 'ready', item });
    setRunInProgress(false);
    setChecked(false);
    setMissing(false);
    setChanged(true);
    focusAfterRender(() => document.getElementById(`${id}-changed`));
  };

  const title = read.kind === 'ready' && listed ? t(remove ? 'attention.held.removeTitle' : 'attention.held.keepTitle', { count }) : t(actionTitle(choice));

  // Closed without an answer after it showed other events than the list behind it: the lists read again.
  const close = () => {
    if (changed) {
      announceAttentionChanged();
    }

    onClose();
  };

  return (
    <Dialog title={title} size="wide" onClose={close} opener={opener}>
      {() => (
        <>
          <div className="body held-dialog">
            {read.kind === 'loading' ? (
              <LoadingLine text={t('attention.held.loading')} />
            ) : read.kind === 'failed' ? (
              <FailedNotice text={t('attention.held.loadFailed')} onRetry={retry} busy={reading} />
            ) : read.kind === 'gone' ? (
              <p role="status">{t('attention.alreadyResolved')}</p>
            ) : (
              <>
                {changed ? (
                  <p className="banner warn held-changed" id={`${id}-changed`} role="alert" tabIndex={-1}>
                    {t('attention.held.changed')}
                  </p>
                ) : null}
                {runInProgress ? (
                  <p className="banner warn held-run" role="alert">
                    {t('flows.delete.runInProgress')}
                  </p>
                ) : null}
                <p className="small">{threshold === null ? t('attention.held.leadNoLimit', { flow: flowName }) : t('attention.held.lead', { flow: flowName, threshold })}</p>
                <div className="held-scroll" tabIndex={0} role="region" aria-label={t('attention.events.label')}>
                  <HeldEventList groups={groups} />
                </div>
                {listed ? (
                  <div className={remove ? 'banner danger held-does' : 'banner info held-does'}>
                    <Icon name={remove ? 'trash' : 'shield'} />
                    <div className="grow">
                      <p>{t(doesText(remove, later), { count })}</p>
                      <p className="muted">{t(remove ? 'attention.held.remove.other' : 'attention.held.keep.other')}</p>
                    </div>
                  </div>
                ) : null}
                {remove && listed ? (
                  <div className="held-confirm">
                    <label className="check" htmlFor={`${id}-check`}>
                      <input
                        id={`${id}-check`}
                        type="checkbox"
                        checked={checked}
                        aria-describedby={missing ? `${id}-missing` : undefined}
                        onChange={(event) => {
                          setChecked(event.target.checked);
                          setMissing(false);
                        }}
                      />
                      <span>{t('attention.held.confirmCheck', { count })}</span>
                    </label>
                    {missing ? (
                      <p className="field-error" id={`${id}-missing`} role="alert">
                        {t('attention.held.confirmMissing')}
                      </p>
                    ) : null}
                  </div>
                ) : null}
              </>
            )}
          </div>
          <footer>
            <span className="spacer" />
            {read.kind === 'gone' ? (
              <button
                type="button"
                className="btn"
                data-autofocus
                onClick={() => {
                  onGone();
                  onClose();
                }}
              >
                {t('attention.held.close')}
              </button>
            ) : (
              <>
                <button type="button" className="btn ghost" onClick={close} data-autofocus>
                  {t('attention.held.cancel')}
                </button>
                {read.kind === 'ready' && !listed ? null : (
                  // While its request is on its way the button is marked unavailable rather than disabled: a disabled
                  // button would give the focus away to the page behind the dialog. confirm ignores the clicks.
                  <button
                    type="button"
                    className={remove ? 'btn danger' : 'btn primary'}
                    onClick={(event) => void confirm(event)}
                    disabled={read.kind !== 'ready'}
                    aria-disabled={checking ? true : undefined}
                  >
                    {checking ? <span className="spin" aria-hidden="true" /> : remove ? <Icon name="trash" size="sm" /> : null}
                    {read.kind === 'ready' ? t(remove ? 'attention.held.removeConfirm' : 'attention.held.keepConfirm', { count }) : t(actionTitle(choice))}
                  </button>
                )}
              </>
            )}
          </footer>
        </>
      )}
    </Dialog>
  );
}

function doesText(remove: boolean, later: Later): MessageKey {
  if (later === null) {
    return remove ? 'attention.held.remove.does' : 'attention.held.keep.does';
  }

  if (later === 'disabled') {
    return remove ? 'attention.held.remove.doesDisabled' : 'attention.held.keep.doesDisabled';
  }

  return remove ? 'attention.held.remove.doesPaused' : 'attention.held.keep.doesPaused';
}

function actionTitle(choice: HeldChoice) {
  return choice === 'removeHeld' ? 'attention.action.removeHeld' : 'attention.action.keepHeld';
}
