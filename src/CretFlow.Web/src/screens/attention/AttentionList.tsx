import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { actionsOf, announceAttentionChanged, type AttentionItem, type FailedItem } from '../../api/attention';
import { announceFlowsChanged, type FlowSummary } from '../../api/flows';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { formatMoment } from '../../messages/format';
import { t } from '../../messages/messages';
import { failureReason } from '../activity/describe';
import { KeepRestDialog, type DeletionOutcome } from '../flows/FlowDeletion';
import { FailedNotice } from '../flows/parts';
import { actionLabels, confirmedActions, doneText, failedText, heldRefusalOf, isFlowAction, laterOf, laterText, refusalText, sendFlowAction, type FlowActionKind, type HeldAnswer, type HeldRefusal, type Later } from './actions';
import { formatEventStart, HeldEventList, HeldRemovalsDialog, heldCount } from './HeldRemovals';
import { correctedOnTheFlow, describeItem, flowKinds, subjectHref, withNodes } from './kinds';
import { useAttentionItems } from './useAttentionItems';

// The open attention items on the overview (REQ-048), in the concept's list: for each, what happened, what CretFlow
// did about it, what the owner can do now, when it was first and last seen, and the buttons that resolve it. An item
// resolved here stays in its place as resolved, saying what the action did, until the overview is left.

// An item resolved on this screen, and where it was listed.
type Resolved = { item: AttentionItem; text: string; index: number };

type Notice = { tone: 'danger' | 'warn'; text: string };

type OpenDialog = { item: AttentionItem; kind: 'removeHeld' | 'keepHeld' | 'keepRemaining'; opener: HTMLElement | null };

export function AttentionList({ onSessionEnded, flows }: { onSessionEnded: () => void; flows: FlowSummary[] | null }) {
  const { state, reload } = useAttentionItems(onSessionEnded);
  const [resolved, setResolved] = useState<Record<string, Resolved>>({});
  const [notices, setNotices] = useState<Record<string, Notice>>({});
  const [busy, setBusy] = useState<{ id: string; kind: FlowActionKind } | null>(null);
  const [loadBusy, setLoadBusy] = useState(false);
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  const running = useRef(false);
  const mounted = useRef(true);
  const focusAfterRender = useFocusAfterRender();
  const prefix = useId();

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const open = state.kind === 'loaded' ? state.items : [];
  const rows = rowsOf(open, resolved);
  const rowId = (id: string) => `${prefix}-${id}`;

  const flowOf = (item: AttentionItem) => (item.subject.kind === 'flow' ? flows?.find((flow) => flow.id.toLowerCase() === item.subject.id.toLowerCase()) : undefined);
  const flowState = (item: AttentionItem) => flowOf(item)?.state ?? null;
  const later = (item: AttentionItem) => laterOf(item.kind, flowOf(item));

  const notice = (id: string, next: Notice | null) =>
    setNotices((current) => {
      const rest = Object.fromEntries(Object.entries(current).filter(([key]) => key !== id));
      return next === null ? rest : { ...rest, [id]: next };
    });

  const markResolved = useCallback(
    (item: AttentionItem, text: string) => {
      const index = rowsOf(open, resolved).findIndex((row) => row.item.id === item.id);
      setResolved((current) => ({ ...current, [item.id]: { item, text, index: index < 0 ? Number.MAX_SAFE_INTEGER : index } }));
      notice(item.id, null);
      focusAfterRender(() => document.getElementById(rowId(item.id)));
    },
    // rowId only joins the prefix.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [open, resolved, focusAfterRender],
  );

  // A refused action says why at its item. Its button was disabled while the request was on its way, which takes the
  // focus off it, and a dialog closed meanwhile gives the focus back to that button: the focus goes to the item's row,
  // as after a success.
  const refused = (item: AttentionItem, next: Notice) => {
    notice(item.id, next);
    focusAfterRender(() => document.getElementById(rowId(item.id)));
  };

  const changed = () => {
    announceAttentionChanged();
    announceFlowsChanged();
  };

  // held: for the held removals' two answers, the links their dialog listed. The answer is the refusal that dialog
  // shows itself while it is still open (S-055: other links are held, or a run of the flow is in progress), else null.
  const run = async (item: AttentionItem, kind: FlowActionKind, flowId: string, count: number | null, held?: HeldAnswer): Promise<HeldRefusal | null> => {
    if (running.current) {
      return null;
    }

    running.current = true;
    setBusy({ id: item.id, kind });
    notice(item.id, null);
    try {
      const answer = await sendFlowAction(kind, flowId, held?.linkIds);
      if (!mounted.current) {
        return null;
      }

      switch (answer.kind) {
        case 'ok':
          markResolved(item, doneText(kind, count, later(item)));
          changed();
          return null;
        case 'not-found':
          markResolved(item, t('attention.alreadyResolved'));
          changed();
          return null;
        case 'conflict': {
          const refusal = heldRefusalOf(answer.problem, held);
          if (refusal !== null) {
            // The dialog shows it: the events held now, or that a run is in progress. The list follows when the dialog
            // closes; read here, a list without the item would take the dialog away before it could say so.
            return refusal;
          }

          // The item may have been resolved meanwhile; otherwise the refusal says why nothing changed. A dialog closed
          // while its request was on its way is answered here too.
          const fresh = await reload();
          if (!mounted.current) {
            return null;
          }

          if (fresh.kind === 'ok' && !fresh.value.some((candidate) => candidate.id === item.id)) {
            markResolved(item, t('attention.alreadyResolved'));
            changed();
          } else {
            refused(item, { tone: 'warn', text: refusalText(answer.problem, flowState(item)) });
          }

          return null;
        }
        case 'inactive':
          refused(item, { tone: 'danger', text: t('attention.inactive') });
          return null;
        case 'signed-out':
          onSessionEnded();
          return null;
        default:
          refused(item, { tone: 'danger', text: failedText(kind) });
          return null;
      }
    } finally {
      running.current = false;
      if (mounted.current) {
        setBusy(null);
      }
    }
  };

  const deletionEnded = (item: AttentionItem) => (outcome: DeletionOutcome) => {
    switch (outcome.kind) {
      case 'done':
        setDialog(null);
        markResolved(item, doneText('keepRemaining', item.details.count ?? null));
        changed();
        return;
      case 'gone':
        setDialog(null);
        markResolved(item, t('attention.alreadyResolved'));
        changed();
        return;
      case 'signed-out':
        onSessionEnded();
    }
  };

  const retryLoad = () => {
    setLoadBusy(true);
    void reload().finally(() => mounted.current && setLoadBusy(false));
  };

  if (state.kind === 'loading' || (state.kind === 'loaded' && rows.length === 0)) {
    return null;
  }

  return (
    <section className="attention" aria-labelledby={`${prefix}-title`}>
      <div className="section-head">
        <h2 id={`${prefix}-title`}>{t('attention.title')}</h2>
        {state.kind === 'loaded' ? <span className="muted">{t('attention.count', { count: open.length })}</span> : null}
      </div>
      {state.kind === 'failed' ? (
        <FailedNotice text={t('attention.loadFailed')} onRetry={retryLoad} busy={loadBusy} />
      ) : (
        <ul className="card attention-list">
          {rows.map((row) =>
            row.resolved === null ? (
              <AttentionRow
                key={row.item.id}
                id={rowId(row.item.id)}
                item={row.item}
                notice={notices[row.item.id] ?? null}
                busy={busy?.id === row.item.id ? busy.kind : null}
                anyBusy={busy !== null}
                later={later(row.item)}
                onAct={(kind, flowId) => void run(row.item, kind, flowId, row.item.details.count ?? null)}
                onDialog={(kind, opener) => setDialog({ item: row.item, kind, opener })}
              />
            ) : (
              <ResolvedRow key={row.item.id} id={rowId(row.item.id)} item={row.item} text={row.resolved} />
            ),
          )}
        </ul>
      )}
      {dialog === null ? null : dialog.kind === 'keepRemaining' ? (
        <KeepRestDialog
          flowId={dialog.item.subject.id}
          name={dialog.item.subject.label ?? t('attention.subject.flowGone')}
          remaining={dialog.item.details.count ?? 0}
          opener={dialog.opener}
          onClose={() => setDialog(null)}
          onOutcome={deletionEnded(dialog.item)}
        />
      ) : (
        <HeldRemovalsDialog
          later={later(dialog.item)}
          flowId={dialog.item.subject.id}
          flowName={dialog.item.subject.label ?? t('attention.subject.flowGone')}
          choice={dialog.kind}
          opener={dialog.opener}
          onClose={() => setDialog(null)}
          onGone={() => {
            markResolved(dialog.item, t('attention.alreadyResolved'));
            changed();
          }}
          onConfirm={async (count, held) => {
            const { item, kind } = dialog;
            const refusal = await run(item, kind, item.subject.id, count, held);
            if (refusal === null) {
              setDialog(null);
            }

            return refusal;
          }}
          onSessionEnded={onSessionEnded}
        />
      )}
    </section>
  );
}

type Row = { item: AttentionItem; resolved: string | null };

// The open items in the API's order, with the items resolved here back at the place where they were listed.
function rowsOf(open: AttentionItem[], resolved: Record<string, Resolved>): Row[] {
  const openIds = new Set(open.map((item) => item.id));
  const rows: Row[] = open.map((item) => ({ item, resolved: null }));
  const done = Object.values(resolved)
    .filter((entry) => !openIds.has(entry.item.id))
    .sort((a, b) => a.index - b.index);
  for (const entry of done) {
    rows.splice(Math.min(entry.index, rows.length), 0, { item: entry.item, resolved: entry.text });
  }

  return rows;
}

type RowProps = {
  id: string;
  later: Later;
  item: AttentionItem;
  notice: Notice | null;
  busy: FlowActionKind | null;
  anyBusy: boolean;
  onAct: (kind: FlowActionKind, flowId: string) => void;
  onDialog: (kind: 'removeHeld' | 'keepHeld' | 'keepRemaining', opener: HTMLElement | null) => void;
};

function AttentionRow({ id, item, notice, later, busy, anyBusy, onAct, onDialog }: RowProps) {
  const described = describeItem(item, later);
  const applied = laterText(later);
  return (
    <li className="attention-item" id={id} tabIndex={-1}>
      <span className={`sev ${described.tone}`} aria-hidden="true">
        <Icon name={described.icon} />
      </span>
      <div className="attention-main">
        <h3 className="attention-title">{described.title}</h3>
        {described.body.map((text, index) => (
          <p className="attention-body" key={index}>
            {text}
          </p>
        ))}
        {described.next === null ? null : <p className="attention-next">{described.next}</p>}
        {item.kind === flowKinds.removalsHeld && item.heldRemovals != null ? <HeldDetails item={item} /> : null}
        {item.kind === flowKinds.itemFailed && item.failedItems != null && item.failedItems.length > 0 ? <FailedItems items={item.failedItems} /> : null}
        {applied === null ? null : (
          <p className="attention-notice info">
            <Icon name="info" size="xs" />
            <span>{applied}</span>
          </p>
        )}
        {notice === null ? null : (
          <p className={`attention-notice ${notice.tone}`} role="alert">
            <Icon name="alert" size="xs" />
            <span>{notice.text}</span>
          </p>
        )}
        <Meta item={item} code={described.code} />
      </div>
      <div className="attention-actions">
        <Actions item={item} known={described.known} busy={busy} disabled={anyBusy} onAct={onAct} onDialog={onDialog} />
      </div>
    </li>
  );
}

function ResolvedRow({ id, item, text }: { id: string; item: AttentionItem; text: string }) {
  const described = describeItem(item);
  return (
    <li className="attention-item resolved" id={id} tabIndex={-1}>
      <span className="sev ok" aria-hidden="true">
        <Icon name="check" />
      </span>
      <div className="attention-main" role="status">
        <h3 className="attention-title">
          {described.title}
          <span className="badge ok plain">{t('attention.resolved')}</span>
        </h3>
        <p className="attention-body">{text}</p>
      </div>
    </li>
  );
}

function Meta({ item, code }: { item: AttentionItem; code: string | null }) {
  const first = <time dateTime={item.firstSeenAt}>{formatMoment(item.firstSeenAt)}</time>;
  const last = <time dateTime={item.lastSeenAt}>{formatMoment(item.lastSeenAt)}</time>;
  const same = formatMoment(item.firstSeenAt) === formatMoment(item.lastSeenAt);
  return (
    <p className="attention-meta">
      <span>{same ? withNodes(t('attention.seen.once'), { first }) : withNodes(t('attention.seen'), { first, last })}</span>
      {code === null ? null : <span className="attention-code">{withNodes(t('attention.code'), { code: <code>{code}</code> })}</span>}
    </p>
  );
}

function HeldDetails({ item }: { item: AttentionItem }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const groups = item.heldRemovals ?? [];
  return (
    <div className="attention-details">
      <button type="button" className="btn ghost sm attention-toggle" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
        <Icon name="chev-left" size="xs" />
        {open ? t('attention.events.hide') : t('attention.events.show', { count: heldCount(groups) })}
      </button>
      <div id={id} hidden={!open}>
        {open ? <HeldEventList groups={groups} /> : null}
      </div>
    </div>
  );
}

const failedShown = 3;

function FailedItems({ items }: { items: FailedItem[] }) {
  const [all, setAll] = useState(false);
  const shown = all ? items : items.slice(0, failedShown);
  return (
    <div className="attention-details">
      <ul className="attention-failed">
        {shown.map((failed, index) => (
          <li key={index}>
            <span className="attention-failed-when">
              {failed.eventStartUtc === null ? t('attention.flow.itemFailed.eventUnknown') : t('attention.flow.itemFailed.event', { date: formatEventStart(failed.eventStartUtc) })}
            </span>
            <span className="attention-failed-why">{failureReason(failed.errorCode)}</span>
            <code>{failed.errorCode}</code>
          </li>
        ))}
      </ul>
      {items.length > failedShown ? (
        <button type="button" className="btn ghost sm attention-toggle" aria-expanded={all} onClick={() => setAll(!all)}>
          {all ? t('attention.events.showFewer') : t('attention.events.showAll', { count: items.length })}
        </button>
      ) : null}
    </div>
  );
}

type ActionsProps = Pick<RowProps, 'item' | 'busy' | 'onAct' | 'onDialog'> & { known: boolean; disabled: boolean };

// The item's actions, by the kinds the API names; an action this screen does not know is left out, and an item without
// a known action links to its subject, as does one whose cause the owner corrects on the flow's page.
function Actions({ item, known, busy, disabled, onAct, onDialog }: ActionsProps) {
  const buttons: ReactNode[] = [];
  let primaryGiven = false;
  for (const action of actionsOf(item)) {
    const connectionId = action.connectionId ?? (item.subject.kind === 'connection' ? item.subject.id : null);
    const flowId = action.flowId ?? (item.subject.kind === 'flow' ? item.subject.id : null);
    if (action.kind === 'reauthorize' && connectionId !== null) {
      buttons.push(
        <Link key={action.kind} className="btn sm primary" href={`/connections/${connectionId}?reauthorize=1`}>
          <Icon name="refresh" size="xs" />
          {t('attention.action.reauthorize')}
        </Link>,
      );
      primaryGiven = true;
    } else if (action.kind === 'updateSecret' && connectionId !== null) {
      buttons.push(
        <Link key={action.kind} className="btn sm" href={`/connections/${connectionId}?secret=1`}>
          <Icon name="key" size="xs" />
          {t('attention.action.updateSecret')}
        </Link>,
      );
      primaryGiven = true;
    } else if (isFlowAction(action.kind) && flowId !== null) {
      const kind = action.kind;
      if (confirmedActions.has(kind)) {
        buttons.push(
          <button
            key={kind}
            type="button"
            className="btn sm"
            disabled={disabled}
            onClick={(event) => onDialog(kind as 'removeHeld' | 'keepHeld' | 'keepRemaining', event.currentTarget)}
          >
            {busy === kind ? <span className="spin" aria-hidden="true" /> : kind === 'removeHeld' ? <Icon name="trash" size="xs" /> : null}
            {t(actionLabels[kind])}
          </button>,
        );
      } else {
        const primary = !primaryGiven;
        primaryGiven = true;
        buttons.push(
          <button key={kind} type="button" className={primary ? 'btn sm primary' : 'btn sm'} disabled={disabled} onClick={() => onAct(kind, flowId)}>
            {busy === kind ? <span className="spin" aria-hidden="true" /> : <Icon name={kind === 'resumeFlow' ? 'play' : 'refresh'} size="xs" />}
            {t(actionLabels[kind])}
          </button>,
        );
      }
    }
  }

  const href = subjectHref(item);
  if ((buttons.length === 0 || !known || correctedOnTheFlow.has(item.kind)) && href !== null && item.subject.label !== null) {
    buttons.push(
      <Link key="open" className="btn sm" href={href}>
        {t(item.subject.kind === 'connection' ? 'attention.action.openConnection' : 'attention.action.openFlow')}
      </Link>,
    );
  }

  return buttons;
}
