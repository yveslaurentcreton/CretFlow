import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import type { ApiAnswer, Problem } from '../../api/connections';
import { deleteFlow, keepRemainingMirrors, type FlowDeleted, type MirrorsChoice } from '../../api/flows';
import { Dialog } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t, type MessageKey } from '../../messages/messages';
import { InactiveNotice } from '../connections/parts';
import { FailedNotice } from './parts';

// Deleting a flow from its page (S-050): the header's menu, the dialog that asks whether to remove or keep the flow's
// events on Google, and, while the flow is being deleted, the notice with the events that remain and, when the removal
// is stuck, "Retry" and "Keep the rest".

// The header's menu of further actions; today only "Delete".
export function FlowMenu({ name, onDelete }: { name: string; onDelete: (opener: HTMLElement | null) => void }) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) {
      return;
    }

    wrap.current?.querySelector<HTMLElement>('[role="menuitem"]')?.focus();
    const closeOutside = (event: MouseEvent) => {
      if (wrap.current !== null && !wrap.current.contains(event.target as Node)) {
        setOpen(false);
      }
    };
    document.addEventListener('mousedown', closeOutside);
    return () => document.removeEventListener('mousedown', closeOutside);
  }, [open]);

  const moveFocus = (event: KeyboardEvent<HTMLDivElement>) => {
    const items = [...(wrap.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [])];
    const index = items.indexOf(document.activeElement as HTMLElement);
    if (event.key === 'Escape') {
      event.stopPropagation();
      setOpen(false);
      button.current?.focus();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const step = event.key === 'ArrowDown' ? 1 : -1;
      items[(index + step + items.length) % items.length]?.focus();
    } else if (event.key === 'Tab') {
      setOpen(false);
    }
  };

  return (
    <div className="menu-wrap" ref={wrap}>
      <button
        ref={button}
        type="button"
        className="btn ghost icon"
        aria-label={t('flows.delete.menu', { name })}
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
      >
        <Icon name="dots" size="sm" />
      </button>
      {open ? (
        <div className="menu row-menu" role="menu" aria-label={t('flows.delete.menu', { name })} onKeyDown={moveFocus}>
          <button
            type="button"
            role="menuitem"
            tabIndex={-1}
            className="danger"
            onClick={() => {
              setOpen(false);
              onDelete(button.current);
            }}
          >
            <Icon name="trash" size="sm" />
            {t('flows.delete.action')}
          </button>
        </div>
      ) : null}
    </div>
  );
}

type Blocked = { kind: 'inactive'; problem: Problem } | { kind: 'failed' };

// What a deletion's request ended in, for the page: done, the flow is gone, or the session ended.
export type DeletionOutcome = { kind: 'done'; choice: MirrorsChoice } | { kind: 'gone' } | { kind: 'signed-out' };

// One request at a time; the answers every deletion shares. handle takes the answers of its own (true when handled).
function useDeletionRequest(onOutcome: (outcome: DeletionOutcome) => void) {
  const [busy, setBusy] = useState(false);
  const [blocked, setBlocked] = useState<Blocked | null>(null);
  const [error, setError] = useState<string | null>(null);
  const running = useRef(false);

  const send = async <T,>(request: () => Promise<ApiAnswer<T>>, done: (value: T) => void) => {
    if (running.current) {
      return;
    }

    running.current = true;
    setBusy(true);
    setError(null);
    try {
      const answer = await request();
      switch (answer.kind) {
        case 'ok':
          setBlocked(null);
          done(answer.value);
          break;
        case 'not-found':
          onOutcome({ kind: 'gone' });
          break;
        case 'signed-out':
          onOutcome({ kind: 'signed-out' });
          break;
        case 'inactive':
          setBlocked({ kind: 'inactive', problem: answer.problem });
          break;
        case 'conflict':
          setBlocked(null);
          setError(conflictText(answer.problem));
          break;
        case 'invalid':
          setBlocked(null);
          setError(answer.problem.title ?? t('flows.refused.other'));
          break;
        default:
          setBlocked({ kind: 'failed' });
      }
    } finally {
      running.current = false;
      setBusy(false);
    }
  };

  return { busy, blocked, error, send };
}

const conflictTexts: Record<string, MessageKey> = {
  runInProgress: 'flows.delete.runInProgress',
  illegalTransition: 'flows.delete.alreadyDeleting',
  notDeleting: 'flows.delete.notDeleting',
  flowChanged: 'flows.delete.flowChanged',
  markerNotRemoved: 'flows.delete.markerNotRemoved',
};

function conflictText(problem: Problem): string {
  const key = problem.reason === null ? undefined : conflictTexts[problem.reason];
  return key === undefined ? (problem.title ?? t('flows.refused.other')) : t(key);
}

// A flow deleted with its events kept whose stop marker stays on the calendar, because the Google connection must be
// signed in again (S-039): the dialog says so, and the deletion ends once the owner closes it.
function MarkerLeft({ name, onClose }: { name: string; onClose: () => void }) {
  return (
    <>
      <div className="body">
        <div className="banner warn notice-block" role="alert">
          <Icon name="alert" />
          <div className="grow">
            <b>{t('flows.delete.markerLeft.title', { name })}</b>
            <p>{t('flows.delete.markerLeft.body', { name })}</p>
          </div>
        </div>
      </div>
      <footer>
        <span className="spacer" />
        <button type="button" className="btn" onClick={onClose} data-autofocus>
          {t('flows.delete.markerLeft.close')}
        </button>
      </footer>
    </>
  );
}

const markerLeft = (value: FlowDeleted) => value !== null && value.markerLeft === true;

function DialogBody({ blocked, busy, failedText, onRetry, children }: { blocked: Blocked | null; busy: boolean; failedText: MessageKey; onRetry: () => void; children: ReactNode }) {
  return (
    <div className="body">
      {blocked === null ? null : blocked.kind === 'inactive' ? (
        <InactiveNotice problem={blocked.problem} onRetry={onRetry} busy={busy} />
      ) : (
        <FailedNotice text={t(failedText)} onRetry={onRetry} busy={busy} />
      )}
      <div hidden={blocked !== null}>{children}</div>
    </div>
  );
}

type DeleteDialogProps = {
  flowId: string;
  name: string;
  // The flow's events on Google: what "remove" removes.
  count: number;
  opener: HTMLElement | null;
  onClose: () => void;
  onOutcome: (outcome: DeletionOutcome) => void;
};

// "Delete {name}?" with the two choices for the flow's events. Nothing is chosen at first and "Delete" sends only once a
// choice is made, so neither a stray Enter nor a click on "Delete" deletes anything by accident.
export function DeleteFlowDialog({ flowId, name, count, opener, onClose, onOutcome }: DeleteDialogProps) {
  const [choice, setChoice] = useState<MirrorsChoice | null>(null);
  const [missing, setMissing] = useState(false);
  const { busy, blocked, error, send } = useDeletionRequest(onOutcome);
  const [left, setLeft] = useState(false);
  const focusAfterRender = useFocusAfterRender();
  const id = useId();

  const remove = () => {
    if (choice === null) {
      setMissing(true);
      focusAfterRender(() => document.getElementById(`${id}-remove`));
      return;
    }

    void send(
      () => deleteFlow(flowId, choice),
      (value) => (markerLeft(value) ? setLeft(true) : onOutcome({ kind: 'done', choice })),
    );
  };

  const deletedWithMarkerLeft = () => onOutcome({ kind: 'done', choice: 'keep' });

  // "Keep" also says what it means later (S-054): a new flow on the same calendars makes copies of its own beside them.
  const options: { value: MirrorsChoice; title: string; detail: MessageKey; later?: MessageKey }[] = [
    { value: 'remove', title: count === 1 ? t('flows.delete.remove.one') : t('flows.delete.remove', { count }), detail: 'flows.delete.remove.hint' },
    { value: 'keep', title: t('flows.delete.keep'), detail: 'flows.delete.keep.hint', later: 'flows.delete.keep.later' },
  ];

  return (
    <Dialog title={t('flows.delete.title', { name })} size="narrow" onClose={left ? deletedWithMarkerLeft : onClose} opener={opener}>
      {() =>
        left ? (
          <MarkerLeft name={name} onClose={deletedWithMarkerLeft} />
        ) : (
          <>
            <DialogBody blocked={blocked} busy={busy} failedText="flows.delete.failed" onRetry={remove}>
              <fieldset className="field radio-group flow-choice flow-delete-choice" aria-describedby={missing ? `${id}-missing` : undefined}>
                <legend className="field-label">{t('flows.delete.legend')}</legend>
                <div className="choice">
                  {options.map((option) => (
                    <label key={option.value}>
                      <input
                        type="radio"
                        name={`${id}-mirrors`}
                        id={`${id}-${option.value}`}
                        value={option.value}
                        checked={choice === option.value}
                        onChange={() => {
                          setChoice(option.value);
                          setMissing(false);
                        }}
                        data-autofocus={option.value === 'remove' ? true : undefined}
                      />
                      <b>{option.title}</b>
                      <small>{option.later === undefined ? t(option.detail) : `${t(option.detail)} ${t(option.later)}`}</small>
                    </label>
                  ))}
                </div>
                {missing ? (
                  <p className="field-error" id={`${id}-missing`} role="alert">
                    {t('flows.delete.choose')}
                  </p>
                ) : null}
              </fieldset>
              <p className="small muted flow-delete-history">{t('flows.delete.history')}</p>
              {error === null ? null : (
                <p className="form-error" role="alert">
                  {error}
                </p>
              )}
            </DialogBody>
            <footer>
              <span className="spacer" />
              <button type="button" className="btn ghost" onClick={onClose}>
                {t('flows.delete.cancel')}
              </button>
              <button type="button" className="btn danger" onClick={remove} disabled={busy || blocked !== null}>
                {busy ? <span className="spin" aria-hidden="true" /> : <Icon name="trash" size="sm" />}
                {t('flows.delete.confirm')}
              </button>
            </footer>
          </>
        )
      }
    </Dialog>
  );
}

type KeepRestProps = { flowId: string; name: string; remaining: number; opener: HTMLElement | null; onClose: () => void; onOutcome: (outcome: DeletionOutcome) => void };

// "Keep the rest" deletes the flow at once: it asks first, naming the events that stay. A removal that stopped with no
// event left stopped at the flow's stop marker, which goes last: then it says what happens to the marker.
export function KeepRestDialog({ flowId, name, remaining, opener, onClose, onOutcome }: KeepRestProps) {
  const { busy, blocked, error, send } = useDeletionRequest(onOutcome);
  const [left, setLeft] = useState(false);
  const deleted = () => onOutcome({ kind: 'done', choice: 'keep' });
  const keep = () =>
    void send(
      () => keepRemainingMirrors(flowId),
      (value) => (markerLeft(value) ? setLeft(true) : deleted()),
    );
  const onlyMarker = remaining === 0;

  return (
    <Dialog title={t(onlyMarker ? 'flows.delete.keepRest.title.marker' : 'flows.delete.keepRest.title')} size="narrow" onClose={left ? deleted : onClose} opener={opener}>
      {() =>
        left ? (
          <MarkerLeft name={name} onClose={deleted} />
        ) : (
          <>
            <DialogBody blocked={blocked} busy={busy} failedText="flows.delete.failed" onRetry={keep}>
              <p className="small">
                {onlyMarker
                  ? t('flows.delete.keepRest.body.marker', { name })
                  : remaining === 1
                    ? t('flows.delete.keepRest.body.one', { name })
                    : t('flows.delete.keepRest.body', { name, remaining })}
              </p>
              {error === null ? null : (
                <p className="form-error" role="alert">
                  {error}
                </p>
              )}
            </DialogBody>
            <footer>
              <span className="spacer" />
              <button type="button" className="btn ghost" onClick={onClose} data-autofocus>
                {t('flows.delete.cancel')}
              </button>
              <button type="button" className="btn danger" onClick={keep} disabled={busy || blocked !== null}>
                {busy ? <span className="spin" aria-hidden="true" /> : null}
                {t(onlyMarker ? 'flows.delete.keepRest.confirm.marker' : 'flows.delete.keepRest.confirm')}
              </button>
            </footer>
          </>
        )
      }
    </Dialog>
  );
}

type NoticeProps = { remaining: number; stuck: boolean; busy: boolean; onRetry: () => void; onKeepRest: (opener: HTMLElement | null) => void };

// A flow in Deleting: how many of its events remain on Google, and when the removal is stuck, the two ways on.
export function DeletionNotice({ remaining, stuck, busy, onRetry, onKeepRest }: NoticeProps) {
  const keepButton = useRef<HTMLButtonElement>(null);
  if (!stuck) {
    return (
      <div className="banner info notice-block flow-deleting" role="status">
        <span className="spin" aria-hidden="true" />
        <div className="grow">
          <b>{remaining === 1 ? t('flows.delete.removing.one') : t('flows.delete.removing', { remaining })}</b>
          <p>{t('flows.page.deleting')}</p>
        </div>
      </div>
    );
  }

  // A removal that stops with no event left stopped at the flow's stop marker, which goes last (S-039).
  return (
    <div className="banner warn notice-block flow-deleting" role="status">
      <Icon name="alert" />
      <div className="grow">
        <b>{remaining === 0 ? t('flows.delete.stuck.marker') : remaining === 1 ? t('flows.delete.stuck.one') : t('flows.delete.stuck', { remaining })}</b>
        <p>{remaining === 0 ? t('flows.delete.stuck.markerBody') : t('flows.delete.stuck.body')}</p>
      </div>
      <div className="flow-deleting-actions">
        <button type="button" className="btn sm primary" onClick={onRetry} disabled={busy}>
          {busy ? <span className="spin" aria-hidden="true" /> : <Icon name="refresh" size="xs" />}
          {t('flows.delete.retry')}
        </button>
        <button ref={keepButton} type="button" className="btn sm" onClick={() => onKeepRest(keepButton.current)} disabled={busy}>
          {t('flows.delete.keepRest')}
        </button>
      </div>
    </div>
  );
}
