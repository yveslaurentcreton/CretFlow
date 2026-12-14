import { useEffect, useId, useRef, useState, type MouseEvent } from 'react';
import { listOpenAttentionItems, type AttentionItem, type HeldRemovalGroup } from '../../api/attention';
import { Dialog } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t } from '../../messages/messages';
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
  flowName: string;
  choice: HeldChoice;
  opener: HTMLElement | null;
  onClose: () => void;
  // The owner confirmed: the caller sends the request and shows its answer. count is the number the dialog named.
  onConfirm: (count: number) => void;
  // The item was resolved meanwhile.
  onGone: () => void;
  onSessionEnded: () => void;
};

// "Remove {count} events from Google?" or "Keep {count} events on Google?", with the events read fresh when it opens,
// what the choice does and how to choose the other one. Neither a stray Enter nor a double click confirms: the focus
// starts on Cancel, the second click of a double click is ignored, and removing needs a ticked box as well.
export function HeldRemovalsDialog({ flowId, flowName, choice, opener, onClose, onConfirm, onGone, onSessionEnded }: DialogProps) {
  const [read, setRead] = useState<Read>({ kind: 'loading' });
  const [checked, setChecked] = useState(false);
  const [missing, setMissing] = useState(false);
  const [reading, setReading] = useState(false);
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
  const count = read.kind === 'ready' ? (read.item.details.count ?? heldCount(groups)) : 0;
  const threshold = read.kind === 'ready' ? (read.item.details.threshold ?? null) : null;
  const remove = choice === 'removeHeld';

  const confirm = (event: MouseEvent<HTMLButtonElement>) => {
    // The second click of a double click, which may have opened this dialog.
    if (event.detail > 1 || read.kind !== 'ready') {
      return;
    }

    if (remove && !checked) {
      setMissing(true);
      focusAfterRender(() => document.getElementById(`${id}-check`));
      return;
    }

    onConfirm(count);
  };

  const title = read.kind === 'ready' ? t(remove ? 'attention.held.removeTitle' : 'attention.held.keepTitle', { count }) : t(actionTitle(choice));

  return (
    <Dialog title={title} size="wide" onClose={onClose} opener={opener}>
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
                <p className="small">{threshold === null ? t('attention.held.leadNoLimit', { flow: flowName }) : t('attention.held.lead', { flow: flowName, threshold })}</p>
                <div className="held-scroll" tabIndex={0} role="region" aria-label={t('attention.events.label')}>
                  <HeldEventList groups={groups} />
                </div>
                <div className={remove ? 'banner danger held-does' : 'banner info held-does'}>
                  <Icon name={remove ? 'trash' : 'shield'} />
                  <div className="grow">
                    <p>{t(remove ? 'attention.held.remove.does' : 'attention.held.keep.does', { count })}</p>
                    <p className="muted">{t(remove ? 'attention.held.remove.other' : 'attention.held.keep.other')}</p>
                  </div>
                </div>
                {remove ? (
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
                <button type="button" className="btn ghost" onClick={onClose} data-autofocus>
                  {t('attention.held.cancel')}
                </button>
                <button type="button" className={remove ? 'btn danger' : 'btn primary'} onClick={confirm} disabled={read.kind !== 'ready'}>
                  {remove ? <Icon name="trash" size="sm" /> : null}
                  {read.kind === 'ready' ? t(remove ? 'attention.held.removeConfirm' : 'attention.held.keepConfirm', { count }) : t(actionTitle(choice))}
                </button>
              </>
            )}
          </footer>
        </>
      )}
    </Dialog>
  );
}

function actionTitle(choice: HeldChoice) {
  return choice === 'removeHeld' ? 'attention.action.removeHeld' : 'attention.action.keepHeld';
}
