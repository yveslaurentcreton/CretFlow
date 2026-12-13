import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { getLinkHistory, type LinkHistory, type LinkState } from '../../api/runs';
import { focusableIn } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { t, type MessageKey } from '../../messages/messages';
import { dayHeading, describeItem, formatClock } from './describe';
import { ActionIcon, eventTime, FieldChanges, ItemError } from './items';
import { FlowName } from './RunRow';

// The history of one appointment across runs (REQ-080, as far as the history API gives it), in a panel at the side:
// what the appointment is now, and every change CretFlow recorded for it, newest first, each with its run. The panel
// is modal: the focus stays in it, Escape closes it, and the focus returns to the button that opened it.

type HistoryState = { kind: 'loading' } | { kind: 'loaded'; history: LinkHistory } | { kind: 'not-found' } | { kind: 'failed' };

const states: Record<LinkState, { key: MessageKey; note: MessageKey; tone: string }> = {
  active: { key: 'activity.history.state.active', note: 'activity.history.note.active', tone: 'ok' },
  retired: { key: 'activity.history.state.retired', note: 'activity.history.note.retired', tone: 'neutral' },
  removed: { key: 'activity.history.state.removed', note: 'activity.history.note.removed', tone: 'neutral' },
};

type HistoryPanelProps = {
  linkId: string;
  flowNames: ReadonlyMap<string, string>;
  timeZone: string;
  opener: HTMLElement | null;
  onClose: () => void;
  onSessionEnded: () => void;
};

export function HistoryPanel({ linkId, flowNames, timeZone, opener, onClose, onSessionEnded }: HistoryPanelProps) {
  const [state, setState] = useState<HistoryState>({ kind: 'loading' });
  const [busy, setBusy] = useState(false);
  const titleId = useId();
  const panel = useRef<HTMLDivElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const close = useRef(onClose);

  useLayoutEffect(() => {
    close.current = onClose;
  });

  const apply = useCallback(
    (answer: Awaited<ReturnType<typeof getLinkHistory>>) => {
      setBusy(false);
      switch (answer.kind) {
        case 'ok':
          setState({ kind: 'loaded', history: answer.value });
          break;
        case 'not-found':
          setState({ kind: 'not-found' });
          break;
        case 'signed-out':
          onSessionEnded();
          break;
        default:
          setState({ kind: 'failed' });
      }
    },
    [onSessionEnded],
  );

  const load = useCallback(() => getLinkHistory(linkId).then(apply), [linkId, apply]);

  useEffect(() => {
    void load();
  }, [load]);

  // Focus into the panel when it opens, back to the opener when it closes.
  useEffect(() => {
    const returnTo = opener ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null);
    heading.current?.focus();
    return () => {
      if (returnTo !== null && returnTo.isConnected) {
        returnTo.focus();
      }
    };
    // The opener is read once, when the panel opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    const keys = (event: KeyboardEvent) => {
      const element = panel.current;
      if (event.defaultPrevented || element === null) {
        return;
      }

      if (event.key === 'Escape') {
        event.preventDefault();
        close.current();
        return;
      }

      if (event.key !== 'Tab') {
        return;
      }

      const focusable = focusableIn(element);
      if (focusable.length === 0) {
        return;
      }

      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      const active = document.activeElement;
      if (event.shiftKey && (active === first || active === heading.current || !element.contains(active))) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && (active === last || !element.contains(active))) {
        event.preventDefault();
        first.focus();
      }
    };

    document.addEventListener('keydown', keys);
    return () => document.removeEventListener('keydown', keys);
  }, []);

  const history = state.kind === 'loaded' ? state.history : null;
  const newestTitle = history?.items.find((item) => item.title !== null)?.title ?? null;
  const newestTime = history?.items.map((item) => eventTime(item, timeZone)).find((time) => time !== null) ?? null;
  const flowName = history === null ? null : (flowNames.get(history.flowId) ?? null);

  return createPortal(
    <div className="scrim act-scrim" onMouseDown={(event) => event.target === event.currentTarget && close.current()}>
      <div ref={panel} className="act-drawer" role="dialog" aria-modal="true" aria-labelledby={titleId}>
        <header className="act-drawer-head">
          <span className="act-drawer-icon" aria-hidden="true">
            <Icon name="clock" />
          </span>
          <div className="grow">
            <p className="act-drawer-kicker">{t('activity.history.title')}</p>
            <h2 id={titleId} ref={heading} tabIndex={-1}>
              {history === null ? t('activity.history.title') : (newestTitle ?? t('activity.history.noTitle'))}
            </h2>
            {history === null ? null : (
              <p className="act-drawer-sub">{[newestTime, flowName].filter((part): part is string => part !== null).join(' · ') || t('activity.history.noTime')}</p>
            )}
          </div>
          <button type="button" className="btn ghost icon sm" aria-label={t('dialog.close')} onClick={() => close.current()}>
            <Icon name="x" size="sm" />
          </button>
        </header>
        <div className="act-drawer-body">
          {state.kind === 'loading' ? (
            <p className="flow-loading" role="status">
              <span className="spin" aria-hidden="true" />
              {t('activity.history.loading')}
            </p>
          ) : state.kind === 'not-found' ? (
            <p className="act-panel-note" role="status">
              {t('activity.history.gone')}
            </p>
          ) : state.kind === 'failed' ? (
            <div className="act-panel-error" role="alert">
              <Icon name="alert" size="sm" />
              <span className="grow">{t('activity.history.failed')}</span>
              <button
                type="button"
                className="btn sm"
                disabled={busy}
                onClick={() => {
                  setBusy(true);
                  void load();
                }}
              >
                <Icon name="refresh" size="xs" />
                {t('activity.retry')}
              </button>
            </div>
          ) : (
            <HistoryBody history={state.history} flowName={flowName} timeZone={timeZone} />
          )}
        </div>
      </div>
    </div>,
    document.body,
  );
}

function HistoryBody({ history, flowName, timeZone }: { history: LinkHistory; flowName: string | null; timeZone: string }) {
  const state = states[history.linkState] ?? states.removed;
  return (
    <>
      <section className="act-link card">
        <span className={`badge ${state.tone}`}>{t(state.key)}</span>
        <p>{t(state.note)}</p>
        <dl className="kv act-link-facts">
          {flowName === null ? null : (
            <>
              <dt>{t('activity.history.flow')}</dt>
              <dd>
                <FlowName className="act-link-flow" flowId={history.flowId} name={flowName} />
              </dd>
            </>
          )}
          <dt>{t('activity.history.entries')}</dt>
          <dd>{String(history.items.length)}</dd>
        </dl>
      </section>
      <h3 className="act-timeline-title">
        {t('activity.history.timeline')} <span className="muted">{t('activity.history.newestFirst')}</span>
      </h3>
      {history.items.length === 0 ? (
        <p className="act-panel-note">{t('activity.history.empty')}</p>
      ) : (
        <ol className="act-timeline">
          {history.items.map((item) => {
            const when = eventTime(item, timeZone);
            return (
              <li key={item.id} className={`act-step ${item.action}`}>
                <ActionIcon action={item.action} />
                <div className="act-step-body">
                  <p className="act-sentence">{describeItem(item, timeZone)}</p>
                  <p className="act-item-sub">
                    <span>{t('activity.history.recorded', { day: dayHeading(item.recordedAt, timeZone), time: formatClock(item.recordedAt, timeZone) })}</span>
                    <Link href={`/activity?run=${item.runId}`}>{t('activity.history.showRun')}</Link>
                  </p>
                  {when === null || item.action === 'updated' ? null : <p className="act-item-sub">{when}</p>}
                  {item.action === 'failed' ? <ItemError code={item.errorCode} /> : null}
                  {item.action === 'updated' || item.action === 'recreated' ? <FieldChanges fields={item.fields} timeZone={timeZone} /> : null}
                </div>
              </li>
            );
          })}
        </ol>
      )}
    </>
  );
}
