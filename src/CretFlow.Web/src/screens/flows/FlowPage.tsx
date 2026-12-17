import { useCallback, useEffect, useId, useRef, useState, type FormEvent, type ReactNode, type Ref } from 'react';
import { announceAttentionChanged } from '../../api/attention';
import { listConnections, type ApiAnswer, type Connection, type Problem } from '../../api/connections';
import {
  actionType,
  announceFlowsChanged,
  disableFlow,
  enableFlow,
  getFlow,
  listNodeTypes,
  retryDeletion,
  runNow,
  saveDefinition,
  triggerType,
  type Flow,
  type FlowState,
  type PauseReason,
} from '../../api/flows';
import { Icon, type IconName } from '../../app/Icon';
import { Link } from '../../app/Link';
import { navigate, replace } from '../../app/router';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { formatMoment } from '../../messages/format';
import { t, type MessageKey } from '../../messages/messages';
import { doneText, failedTexts, heldRefusalOf, refusalText, sendFlowAction, type FlowActionKind, type HeldAnswer, type HeldRefusal, type Later } from '../attention/actions';
import { FlowOpenItems } from '../attention/FlowOpenItems';
import { FlowPauseActions } from '../attention/FlowPauseActions';
import { InactiveNotice } from '../connections/parts';
import { EmptyState } from '../NothingYet';
import { DeleteFlowDialog, DeletionNotice, FlowMenu, KeepRestDialog, type DeletionOutcome } from './FlowDeletion';
import { FlowForm, fieldToFocus } from './FlowForm';
import { connectionLabel, ReauthorizeNotice, reauthorizeHref, type ReauthorizeVariant } from './notices';
import { FailedNotice, LoadingLine, momentOrNever, pauseReasons, StateBadge, usePolling } from './parts';
import {
  checkValues,
  connectionOfNode,
  definitionWith,
  errorsOfProblem,
  fieldOrder,
  limitsOf,
  sameValues,
  settingsOfDefinition,
  valuesOf,
  type Errors,
  type FormValues,
  type Limits,
} from './values';

// flow is the flow as the form was loaded or saved; summary the flow as the page read it last, which its state, counts
// and progress come from (S-054: the page reads its own flow, not the list).
type Loaded = { flow: Flow; summary: Flow | null; connections: Connection[]; limits: Limits; at: number };

type PageState = { kind: 'loading' } | { kind: 'ready' } | { kind: 'inactive'; problem: Problem; retry?: () => void } | { kind: 'failed' } | { kind: 'not-found' };

type Notice =
  | { kind: 'created' }
  | { kind: 'switched'; enabled: boolean }
  | { kind: 'runStarted'; at: string }
  | { kind: 'runInProgress' }
  | { kind: 'noFreeSlot' }
  | { kind: 'flowNotActive'; state: string | null }
  | { kind: 'versionChanged' }
  | { kind: 'connectionsFixed' }
  | { kind: 'saveRunInProgress' }
  | { kind: 'flowChanged'; during: 'save' | 'switch' }
  | { kind: 'illegalTransition'; state: string | null }
  | { kind: 'reauthorize'; connectionId: string; scopes: string[]; variant: ReauthorizeVariant }
  | { kind: 'definitionInvalid'; other: string[] }
  | { kind: 'refused'; text: string }
  | { kind: 'done'; text: string }
  | { kind: 'failed'; text: MessageKey; retry: () => void };

type Action = 'save' | 'switch' | 'run' | 'load' | 'retry' | FlowActionKind;

// The deletion's dialogs (S-050) and the control that opened each, which gets the focus back.
type OpenDialog = { kind: 'delete' | 'keepRest'; opener: HTMLElement | null };

// The flow page (S-049): the header with the state, the enabled switch, "Run now" and the menu with "Delete" (S-050); the
// facts; a notice for a pause or a deletion; and the template's settings with "Save".
export function FlowPage({ flowId, onSessionEnded }: { flowId: string; onSessionEnded: () => void }) {
  const [page, setPage] = useState<PageState>({ kind: 'loading' });
  const [data, setData] = useState<Loaded | null>(null);
  const [values, setValues] = useState<FormValues | null>(null);
  const [saved, setSaved] = useState<FormValues | null>(null);
  const [errors, setErrors] = useState<Errors>({});
  const [notice, setNotice] = useState<Notice | null>(null);
  const [savedNote, setSavedNote] = useState<string | null>(null);
  const [busy, setBusy] = useState<Action | null>(null);
  const running = useRef(false);
  const mounted = useRef(true);
  const idPrefix = useId();
  const heading = useRef<HTMLHeadingElement>(null);
  const noticeRef = useRef<HTMLDivElement>(null);
  const runButton = useRef<HTMLButtonElement>(null);
  // Every read of the flow takes the next number; an answer is shown only when no later read was started, so an answer
  // that was overtaken (a poll sent before a switch) cannot bring back an old state.
  const flowReads = useRef(0);
  // "Try again" repeats an action through its own control, so it sends what the page holds now.
  const form = useRef<HTMLFormElement>(null);
  const switchButton = useRef<HTMLButtonElement>(null);
  const focusAfterRender = useFocusAfterRender();
  // An action to repeat once the page is shown again, when its controls are back.
  const [repeat, setRepeat] = useState<{ run: () => void } | null>(null);
  const [dialog, setDialog] = useState<OpenDialog | null>(null);
  // Whether the flow was being deleted at the last read: once its removal has deleted it, the page goes to the list.
  const wasDeleting = useRef(false);
  useEffect(() => {
    repeat?.run();
  }, [repeat]);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // The answers every call shares; true when the answer was handled here.
  const common = useCallback(
    (answer: ApiAnswer<unknown>, retry: () => void, failedText: MessageKey): boolean => {
      switch (answer.kind) {
        case 'signed-out':
          onSessionEnded();
          return true;
        case 'not-found':
          setPage({ kind: 'not-found' });
          return true;
        case 'inactive':
          // Try again shows the page again, with what the owner entered, and repeats the request.
          setPage({
            kind: 'inactive',
            problem: answer.problem,
            retry: () => {
              setPage({ kind: 'ready' });
              setRepeat({ run: retry });
            },
          });
          return true;
        case 'failed':
          setNotice({ kind: 'failed', text: failedText, retry });
          focusAfterRender(() => noticeRef.current?.querySelector<HTMLElement>('button'));
          return true;
        default:
          return false;
      }
    },
    [focusAfterRender, onSessionEnded],
  );

  // One request at a time: a second click while one runs sends nothing. The answer is the work's, or undefined when
  // nothing was sent.
  const act = useCallback(async <T,>(action: Action, work: () => Promise<T>): Promise<T | undefined> => {
    if (running.current) {
      return undefined;
    }

    running.current = true;
    setBusy(action);
    try {
      return await work();
    } finally {
      running.current = false;
      if (mounted.current) {
        setBusy(null);
      }
    }
  }, []);

  // Reads the flow and the connections. The form takes the stored settings unless the owner has changed them and
  // keepChanges is set.
  const show = useCallback(
    ([flow, connections, nodeTypes]: [ApiAnswer<Flow>, ApiAnswer<Connection[]>, ApiAnswer<{ settingsSchema: unknown }[]>], keepChanges: boolean, read: number) => {
      if (!mounted.current) {
        return;
      }

      if (flow.kind !== 'ok' || connections.kind !== 'ok') {
        const answer = flow.kind !== 'ok' ? flow : connections;
        if (answer.kind === 'signed-out') {
          onSessionEnded();
        } else if (answer.kind === 'not-found') {
          setPage({ kind: 'not-found' });
        } else if (answer.kind === 'inactive') {
          setPage({ kind: 'inactive', problem: answer.problem });
        } else {
          setPage({ kind: 'failed' });
        }

        return;
      }

      const stored = storedValues(flow.value);
      setData((current) => ({
        flow: flow.value,
        summary: read === flowReads.current || current === null ? flow.value : current.summary,
        connections: connections.value,
        // Without the node types the form checks whole numbers and leaves the ranges to the server.
        limits: nodeTypes.kind === 'ok' ? limitsOf(nodeTypes.value) : (current?.limits ?? {}),
        at: Date.now(),
      }));
      setSaved(stored);
      setValues((current) => (keepChanges && current !== null ? current : stored));
      setPage({ kind: 'ready' });
    },
    [onSessionEnded],
  );

  const load = useCallback(
    (keepChanges: boolean) => {
      const read = ++flowReads.current;
      return Promise.all([getFlow(flowId), listConnections(), listNodeTypes()]).then((answers) => show(answers, keepChanges, read));
    },
    [flowId, show],
  );

  useEffect(() => {
    const created = new URLSearchParams(window.location.search).get('created') === '1';
    if (window.location.search !== '') {
      replace(window.location.pathname);
    }

    void load(false).then(() => {
      if (!mounted.current) {
        return;
      }

      if (created) {
        setNotice({ kind: 'created' });
      }

      focusAfterRender(() => heading.current);
    });
  }, [load, focusAfterRender]);

  // The state, the counts and a run's progress come from the flow's own answer, read again while the page is visible.
  // The form keeps the settings it was loaded with: a poll changes what the page shows, not what a save sends.
  const poll = useCallback(async () => {
    const read = ++flowReads.current;
    const answer = await getFlow(flowId);
    if (!mounted.current || read !== flowReads.current) {
      return;
    }

    if (answer.kind === 'ok') {
      setData((current) => (current === null ? current : { ...current, summary: answer.value, at: Date.now() }));
    } else if (answer.kind === 'not-found') {
      if (wasDeleting.current) {
        navigate('/flows');
        return;
      }

      setPage({ kind: 'not-found' });
    } else if (answer.kind === 'signed-out') {
      onSessionEnded();
    } else {
      setData((current) => (current === null ? current : { ...current, at: Date.now() }));
    }
  }, [flowId, onSessionEnded]);

  const summary = data?.summary ?? null;
  const isRunning = summary?.running ?? false;
  const deletingNow = (summary?.state ?? data?.flow.state) === 'deleting';
  useEffect(() => {
    wasDeleting.current = deletingNow;
  }, [deletingNow]);
  usePolling(poll, isRunning, data?.at, page.kind === 'ready');

  if (page.kind !== 'ready' || data === null || values === null || saved === null) {
    return (
      <PageFrame>
        {page.kind === 'not-found' ? (
          <Gone />
        ) : page.kind === 'inactive' ? (
          <InactiveNotice problem={page.problem} onRetry={page.retry ?? (() => void act('load', () => load(true)))} busy={busy !== null} />
        ) : page.kind === 'failed' ? (
          <FailedNotice text={t('flows.failed.flow')} onRetry={() => void act('load', () => load(true))} busy={busy !== null} />
        ) : (
          <LoadingLine text={t('flows.page.loading')} />
        )}
      </PageFrame>
    );
  }

  const { flow, connections, limits } = data;
  const name = summary?.name ?? flow.name;
  const state: FlowState = summary?.state ?? flow.state;
  const pauseReason: PauseReason | null = summary === null ? flow.pauseReason : summary.pauseReason;
  const enabled = state === 'active' || state === 'paused';
  const deleting = state === 'deleting';
  const dirty = !sameValues(values, saved);
  // A flow being deleted says so first: a run in progress then is the removal of its events, not a run.
  const runBlock: MessageKey | null = deleting
    ? 'flows.run.deleting'
    : isRunning
      ? 'flows.runInProgress'
      : state === 'disabled'
        ? 'flows.run.disabled'
        : state === 'paused'
          ? 'flows.run.paused'
          : null;
  const stored = settingsOfDefinition(flow.definition);
  const sourceId = connectionOfNode(flow.definition, triggerType);
  const targetId = connectionOfNode(flow.definition, actionType);
  const target = connections.find((connection) => connection.id === targetId);
  const storedCalendar = flow.definition.nodes.find((node) => node.type === actionType)?.settings.calendarName;
  const calendarName = typeof storedCalendar === 'string' ? storedCalendar : (target?.targetCalendarName ?? t('flows.route.unknown'));
  // A flow with mirrors keeps the connections it has (S-054): they are shown, and a save sends them, whatever the form
  // held before the page learned that the flow has mirrors.
  const connectionsFixed = summary?.connectionsFixed ?? flow.connectionsFixed;

  const showNotice = (next: Notice, focus = true) => {
    setNotice(next);
    if (focus) {
      focusAfterRender(() => noticeRef.current);
    }
  };

  const reload = () => {
    setNotice(null);
    setErrors({});
    void act('load', () => load(false));
  };

  const conflict = (problem: Problem, during: 'save' | 'switch', variant: ReauthorizeVariant) => {
    switch (problem.reason) {
      case 'versionChanged':
        showNotice({ kind: 'versionChanged' });
        return;
      case 'connectionsFixed':
        showNotice({ kind: 'connectionsFixed' });
        return;
      case 'runInProgress':
        showNotice({ kind: 'saveRunInProgress' });
        return;
      case 'flowChanged':
        showNotice({ kind: 'flowChanged', during });
        return;
      case 'reauthorizationRequired':
        showNotice({ kind: 'reauthorize', connectionId: problem.connectionId ?? sourceId, scopes: problem.scopes, variant });
        return;
      case 'illegalTransition':
        showNotice({ kind: 'illegalTransition', state: problem.state });
        return;
      case 'sourceInUse':
        setErrors({ sourceConnectionId: t('flows.sourceInUse', { flow: problem.flowName ?? t('flows.route.unknown') }) });
        focusAfterRender(() => fieldToFocus(idPrefix, 'sourceConnectionId'));
        return;
      case 'definitionInvalid': {
        const { errors: found, other } = errorsOfProblem(problem, limits, flow.definition);
        setErrors(found);
        showNotice({ kind: 'definitionInvalid', other });
        return;
      }
      default:
        showNotice({ kind: 'refused', text: problem.title ?? t('flows.refused.other') });
    }
  };

  const save = async () => {
    setNotice(null);
    setSavedNote(null);
    const local = checkValues(values, true, limits);
    if (Object.keys(local).length > 0) {
      setErrors(local);
      const first = fieldOrder.find((field) => local[field] !== undefined);
      focusAfterRender(() => (first === undefined ? null : fieldToFocus(idPrefix, first)));
      return;
    }

    const definition = definitionWith(flow.definition, connectionsFixed ? { ...values, sourceConnectionId: sourceId, targetConnectionId: targetId } : values, connections);
    // The name goes with the save only when the owner changed it, so a save of the settings never undoes a rename made
    // elsewhere meanwhile.
    const renamed = values.name.trim() !== flow.name;
    const answer = await saveDefinition(flow.id, definition, flow.version, renamed ? values.name : undefined);
    if (!mounted.current) {
      return;
    }

    switch (answer.kind) {
      case 'ok': {
        const savedName = answer.value.name;
        setErrors({});
        setData((current) =>
          current === null
            ? current
            : {
                ...current,
                flow: {
                  ...current.flow,
                  name: savedName,
                  version: answer.value.version,
                  definition,
                  // A rename alone, or a change of positions only, keeps the version and the time it was saved.
                  definitionSavedAt: answer.value.version === current.flow.version ? current.flow.definitionSavedAt : new Date().toISOString(),
                },
                summary: current.summary === null ? null : { ...current.summary, name: savedName },
              },
        );
        setSaved({ ...values, name: savedName });
        setValues({ ...values, name: savedName });
        setSavedNote(t('flows.saved', { version: answer.value.version }));
        if (renamed) {
          announceFlowsChanged();
        }

        void poll();
        return;
      }
      case 'invalid': {
        const { errors: found, other } = errorsOfProblem(answer.problem, limits, definition);
        setErrors(found);
        if (other.length > 0 || Object.keys(found).length === 0) {
          showNotice({ kind: 'refused', text: other.length > 0 ? other.join(' ') : (answer.problem.title ?? t('flows.refused.other')) });
        } else {
          const first = fieldOrder.find((field) => found[field] !== undefined);
          focusAfterRender(() => (first === undefined ? null : fieldToFocus(idPrefix, first)));
        }

        return;
      }
      case 'conflict':
        conflict(answer.problem, 'save', 'save');
        return;
      default:
        common(answer, () => form.current?.requestSubmit(), 'flows.failed.save');
    }
  };

  const toggle = async () => {
    setNotice(null);
    const answer = enabled ? await disableFlow(flow.id) : await enableFlow(flow.id);
    if (!mounted.current) {
      return;
    }

    if (answer.kind === 'ok') {
      announceFlowsChanged();
      await load(true);
      if (mounted.current) {
        setNotice({ kind: 'switched', enabled: !enabled });
      }

      return;
    }

    if (answer.kind === 'conflict') {
      conflict(answer.problem, 'switch', 'enable');
      return;
    }

    if (!common(answer, () => switchButton.current?.click(), 'flows.failed.switch')) {
      refusedNotice(answer, true);
    }
  };

  // A refusal that has no words of its own (a 400): the server's title, or a plain one.
  const refusedNotice = (answer: ApiAnswer<unknown>, focus: boolean) => {
    showNotice({ kind: 'refused', text: (answer.kind === 'invalid' ? answer.problem.title : null) ?? t('flows.refused.other') }, focus);
  };

  const startRun = async () => {
    setNotice(null);
    const answer = await runNow(flow.id);
    if (!mounted.current) {
      return;
    }

    const markRunning = () =>
      setData((current) =>
        current === null || current.summary === null ? current : { ...current, summary: { ...current.summary, running: true, progress: null }, at: Date.now() },
      );
    if (answer.kind === 'ok') {
      markRunning();
      showNotice({ kind: 'runStarted', at: answer.value.startedAt }, false);
      return;
    }

    if (answer.kind === 'conflict') {
      switch (answer.problem.reason) {
        case 'runInProgress':
          markRunning();
          showNotice({ kind: 'runInProgress' }, false);
          return;
        case 'noFreeSlot':
          showNotice({ kind: 'noFreeSlot' }, false);
          return;
        case 'flowNotActive':
          showNotice({ kind: 'flowNotActive', state: answer.problem.state }, false);
          void poll();
          return;
        default:
          showNotice({ kind: 'refused', text: answer.problem.title ?? t('flows.refused.other') }, false);
          return;
      }
    }

    if (!common(answer, () => runButton.current?.click(), 'flows.failed.run')) {
      refusedNotice(answer, false);
    }
  };

  // A delete, or "Keep the rest", ended: the flow is deleted, or its removal goes on in the background; either way the
  // page goes to the list, which shows what is left.
  const deletionEnded = (outcome: DeletionOutcome) => {
    switch (outcome.kind) {
      case 'done':
        setDialog(null);
        announceFlowsChanged();
        navigate('/flows');
        return;
      case 'gone':
        setDialog(null);
        setPage({ kind: 'not-found' });
        return;
      case 'signed-out':
        onSessionEnded();
    }
  };

  const retryRemoval = async () => {
    setNotice(null);
    const answer = await retryDeletion(flow.id);
    if (!mounted.current) {
      return;
    }

    if (answer.kind === 'ok') {
      setData((current) => (current === null || current.summary === null ? current : { ...current, summary: { ...current.summary, deletionStuck: false }, at: Date.now() }));
      void poll();
      return;
    }

    if (answer.kind === 'conflict') {
      showNotice({ kind: 'refused', text: answer.problem.reason === 'runInProgress' ? t('flows.delete.runInProgress') : (answer.problem.title ?? t('flows.refused.other')) }, false);
      void poll();
      return;
    }

    if (!common(answer, () => void act('retry', retryRemoval), 'flows.delete.failed.retry')) {
      refusedNotice(answer, false);
    }
  };

  // "Remove them", "Keep them" and "Resume" on the pause notice (S-051), as the attention list sends them. held: for
  // the held removals' two answers, the links their dialog listed. The answer is the refusal that dialog shows itself
  // while it is still open (S-055: other links are held, or a run of the flow is in progress), else null.
  const resolvePause = async (kind: FlowActionKind, count: number | null, later: Later = null, held?: HeldAnswer): Promise<HeldRefusal | null> => {
    setNotice(null);
    const answer = await sendFlowAction(kind, flow.id, held?.linkIds);
    if (!mounted.current) {
      return null;
    }

    // The dialog shows it: the events held now, or that a run is in progress; the lists follow when it closes. Without
    // an open dialog, as when it was closed while the request was on its way, the page says below that nothing was
    // changed.
    const refusal = answer.kind === 'conflict' ? heldRefusalOf(answer.problem, held) : null;
    if (refusal !== null) {
      return refusal;
    }

    if (answer.kind === 'ok' || answer.kind === 'conflict') {
      announceFlowsChanged();
      announceAttentionChanged();
      await load(true);
      if (mounted.current) {
        // The pause notice and its buttons are gone or changed: the focus goes to what the action did.
        showNotice(answer.kind === 'ok' ? { kind: 'done', text: doneText(kind, count, later) } : { kind: 'refused', text: refusalText(answer.problem, state) });
      }

      return null;
    }

    // "Try again" repeats the request with the links the dialog listed. Its dialog is closed by then, so the page says
    // it when other links are held.
    if (!common(answer, () => void act(kind, () => resolvePause(kind, count, later, held)), failedTexts[kind])) {
      refusedNotice(answer, false);
    }

    return null;
  };

  const clickRun = () => {
    // While a run is under way, or the flow does not run, the button says why and sends nothing.
    if (runBlock !== null) {
      return;
    }

    void act('run', startRun);
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    void act('save', save);
  };

  const discard = () => {
    setValues(saved);
    setErrors({});
    setSavedNote(null);
  };

  const windowText = t('flows.fact.windowValue', { back: stored.daysBack, ahead: stored.daysAhead, interval: stored.intervalMinutes });

  return (
    <PageFrame>
      <header className="flow-head">
        <div className="flow-title">
          <h1 ref={heading} tabIndex={-1}>
            {name}
          </h1>
          <StateBadge
            state={state}
            late={summary?.late ?? false}
            running={isRunning}
            progress={summary?.progress ?? null}
            lastRunAt={summary?.lastRunAt ?? flow.lastRunAt}
            lastSuccessAt={summary?.lastSuccessAt ?? flow.lastSuccessAt}
            linkCount={summary?.linkCount}
            deletionStuck={summary?.deletionStuck}
          />
          <span className="chip" title={t('flows.fact.version')}>
            {t('flows.versionChip', { version: flow.version })}
          </span>
        </div>
        <span className="spacer" />
        <div className="flow-actions">
          <span className="flow-head-note" id={`${idPrefix}-run-note`}>
            {runBlock === null ? t('flows.page.lastCheck', { time: momentOrNever(summary?.lastRunAt ?? flow.lastRunAt) }) : t(runBlock)}
          </span>
          <span className="vsep" aria-hidden="true" />
          <button
            ref={switchButton}
            type="button"
            className="switch"
            aria-pressed={enabled}
            disabled={deleting || busy === 'switch'}
            onClick={() => void act('switch', toggle)}
          >
            <span className="switch-track" aria-hidden="true" />
            {t('flows.enabled')}
          </button>
          <button
            ref={runButton}
            type="button"
            className="btn primary"
            aria-disabled={runBlock !== null || busy === 'run'}
            aria-describedby={runBlock === null ? undefined : `${idPrefix}-run-note`}
            onClick={clickRun}
          >
            {busy === 'run' || (isRunning && !deleting) ? <span className="spin" aria-hidden="true" /> : <Icon name="play" size="sm" />}
            {t('flows.runNow')}
          </button>
          {deleting ? null : <FlowMenu name={name} onDelete={(opener) => setDialog({ kind: 'delete', opener })} />}
        </div>
      </header>

      <div className="flow-notices" aria-live="polite">
        {notice === null ? null : <PageNotice notice={notice} connections={connections} onReload={reload} busy={busy !== null} ref={noticeRef} />}
      </div>
      {state === 'paused' ? (
        <PauseNotice reason={pauseReason} sourceId={sourceId} targetId={targetId} connections={connections} pausedAt={summary?.pausedAt ?? flow.pausedAt}>
          <FlowPauseActions
            flowId={flow.id}
            flowName={name}
            reason={pauseReason}
            busy={busy !== null && busy in failedTexts ? (busy as FlowActionKind) : null}
            disabled={busy !== null}
            onAct={async (kind, count, held) => (await act(kind, () => resolvePause(kind, count, null, held))) ?? null}
            onGone={() => void act('load', () => load(true))}
            onSessionEnded={onSessionEnded}
          />
        </PauseNotice>
      ) : null}
      <FlowOpenItems
        flowId={flow.id}
        flowName={name}
        flow={{ state, pauseReason }}
        busy={busy !== null && busy in failedTexts ? (busy as FlowActionKind) : null}
        disabled={busy !== null}
        onAct={async (kind, count, later, held) => (await act(kind, () => resolvePause(kind, count, later, held))) ?? null}
        onGone={() => void act('load', () => load(true))}
        onSessionEnded={onSessionEnded}
      />
      {deleting ? (
        <DeletionNotice
          remaining={summary?.linkCount ?? 0}
          stuck={summary?.deletionStuck ?? false}
          busy={busy === 'retry'}
          onRetry={() => void act('retry', retryRemoval)}
          onKeepRest={(opener) => setDialog({ kind: 'keepRest', opener })}
        />
      ) : null}
      {dialog?.kind === 'delete' ? (
        <DeleteFlowDialog flowId={flow.id} name={name} count={summary?.linkCount ?? 0} opener={dialog.opener} onClose={() => setDialog(null)} onOutcome={deletionEnded} />
      ) : dialog?.kind === 'keepRest' ? (
        <KeepRestDialog flowId={flow.id} name={name} remaining={summary?.linkCount ?? 0} opener={dialog.opener} onClose={() => setDialog(null)} onOutcome={deletionEnded} />
      ) : null}

      <section className="card flow-facts" aria-labelledby={`${idPrefix}-facts`}>
        <h2 className="sr-only" id={`${idPrefix}-facts`}>
          {t('flows.facts.title')}
        </h2>
        <dl>
          <Fact label={t('flows.fact.source')}>
            <span className="prov">
              <Icon name="ms" />
            </span>
            {connectionLabel(connections, sourceId)}
          </Fact>
          <Fact label={t('flows.fact.target')}>
            <span className="prov">
              <Icon name="google" />
            </span>
            {calendarName}
            <span className="muted">{` · ${connectionLabel(connections, targetId)}`}</span>
          </Fact>
          <Fact label={t('flows.fact.window')}>
            <span>{windowText}</span>
            <span className="flow-fact-sub">
              {(summary?.lastRebaselineAt ?? flow.lastRebaselineAt) === null
                ? t('flows.noRebaseline')
                : t('flows.lastRebaseline', { time: formatMoment(summary?.lastRebaselineAt ?? flow.lastRebaselineAt ?? '') })}
            </span>
          </Fact>
          <Fact label={t('flows.fact.lastCheck')}>{momentOrNever(summary?.lastRunAt ?? flow.lastRunAt)}</Fact>
          <Fact label={t('flows.fact.lastChange')}>{momentOrNever(summary?.lastChangeAt ?? null)}</Fact>
          <Fact label={t('flows.fact.mirrored')}>{String(summary?.mirroredCount ?? 0)}</Fact>
          <Fact label={t('flows.fact.unanswered')}>{String(summary?.unansweredCount ?? 0)}</Fact>
          <Fact label={t('flows.fact.version')}>{t('flows.fact.versionValue', { version: flow.version, time: formatMoment(flow.definitionSavedAt) })}</Fact>
          {state === 'active' && (summary?.nextDueAt ?? flow.nextDueAt) !== null && !isRunning ? <Fact label={t('flows.fact.nextCheck')}>{formatMoment(summary?.nextDueAt ?? flow.nextDueAt ?? '')}</Fact> : null}
        </dl>
        <Link className="flow-facts-link" href={`/activity?flow=${flow.id}`}>
          <Icon name="activity" size="xs" />
          {t('flows.page.activity')}
        </Link>
      </section>

      <form ref={form} className="card flow-form" onSubmit={submit} noValidate aria-labelledby={`${idPrefix}-settings`}>
        <h2 className="flow-form-title" id={`${idPrefix}-settings`}>
          {t('flows.page.settings')}
        </h2>
        {/* A flow being deleted keeps its settings as they are: they are shown, not offered. */}
        <fieldset className="flow-form-lock" disabled={deleting}>
          <FlowForm
            idPrefix={idPrefix}
            values={values}
            onChange={(patch) => setValues({ ...values, ...patch })}
            errors={errors}
            connections={connections}
            flowId={flow.id}
            withName
            fixed={connectionsFixed ? { calendarName, sourceConnectionId: sourceId, targetConnectionId: targetId } : null}
          />
        </fieldset>
        <footer className="flow-form-foot">
          <span className="hint" role="status">
            {dirty ? t('flows.unsaved') : (savedNote ?? t('flows.savedVersion', { version: flow.version }))}
          </span>
          <span className="spacer" />
          <button type="button" className="btn ghost" disabled={!dirty || busy !== null} onClick={discard}>
            {t('flows.discard')}
          </button>
          <button type="submit" className="btn primary" disabled={!dirty || deleting || busy !== null}>
            {busy === 'save' ? <span className="spin" aria-hidden="true" /> : null}
            {t(busy === 'save' ? 'flows.saving' : 'flows.save')}
          </button>
        </footer>
      </form>
    </PageFrame>
  );
}

function storedValues(flow: Flow): FormValues {
  return valuesOf(settingsOfDefinition(flow.definition), flow.name, connectionOfNode(flow.definition, triggerType), connectionOfNode(flow.definition, actionType));
}

function PageFrame({ children }: { children: ReactNode }) {
  return (
    <div className="page flows flow-page">
      <Link className="flow-back" href="/flows">
        <Icon name="chev-left" size="xs" />
        {t('flows.back')}
      </Link>
      {children}
    </div>
  );
}

function Gone() {
  return (
    <EmptyState title={t('flows.notFound')} body={t('flows.notFound.body')}>
      <Link className="btn sm" href="/flows">
        {t('flows.notFound.back')}
      </Link>
    </EmptyState>
  );
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flow-fact">
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

const stateNames: Record<string, MessageKey> = {
  disabled: 'flows.stateName.disabled',
  active: 'flows.stateName.active',
  paused: 'flows.stateName.paused',
  deleting: 'flows.stateName.deleting',
};

function stateName(state: string | null): string {
  const key = state === null ? undefined : stateNames[state];
  return key === undefined ? t('flows.stateName.unknown') : t(key);
}

type NoticeProps = { notice: Notice; connections: Connection[]; onReload: () => void; busy: boolean };

// What an action answered, in words of its own and with the way on where there is one.
const PageNotice = ({ ref, notice, connections, onReload, busy }: NoticeProps & { ref: Ref<HTMLDivElement> }) => {
  if (notice.kind === 'reauthorize') {
    return <ReauthorizeNotice ref={ref} label={connectionLabel(connections, notice.connectionId)} connectionId={notice.connectionId} scopes={notice.scopes} variant={notice.variant} />;
  }

  if (notice.kind === 'failed') {
    return (
      <div ref={ref} tabIndex={-1}>
        <FailedNotice text={t(notice.text)} onRetry={notice.retry} busy={busy} />
      </div>
    );
  }

  let tone: 'info' | 'ok' | 'warn' | 'danger' = 'warn';
  let icon: IconName = 'alert';
  let title: string;
  let body: ReactNode = null;
  let reloadButton = false;
  switch (notice.kind) {
    case 'created':
      tone = 'ok';
      icon = 'check';
      title = t('flows.created');
      body = t('flows.created.body');
      break;
    case 'switched':
      tone = 'ok';
      icon = 'check';
      title = t(notice.enabled ? 'flows.switched.enabled' : 'flows.switched.disabled');
      break;
    case 'runStarted':
      tone = 'info';
      icon = 'play';
      title = t('flows.runStarted', { time: formatMoment(notice.at) });
      break;
    case 'runInProgress':
      tone = 'info';
      icon = 'info';
      title = t('flows.runInProgress');
      body = t('flows.runInProgress.body');
      break;
    case 'noFreeSlot':
      title = t('flows.noFreeSlot');
      break;
    case 'flowNotActive':
      title = t('flows.flowNotActive', { state: stateName(notice.state) });
      break;
    case 'versionChanged':
      title = t('flows.conflict');
      reloadButton = true;
      break;
    case 'connectionsFixed':
      title = t('flows.connectionsFixed');
      reloadButton = true;
      break;
    case 'saveRunInProgress':
      tone = 'info';
      icon = 'info';
      title = t('flows.save.runInProgress');
      break;
    case 'flowChanged':
      title = t(notice.during === 'save' ? 'flows.flowChanged.save' : 'flows.flowChanged.switch');
      reloadButton = true;
      break;
    case 'illegalTransition':
      title = notice.state === 'deleting' ? t('flows.illegalTransition.deleting') : t('flows.illegalTransition', { state: stateName(notice.state) });
      reloadButton = true;
      break;
    case 'definitionInvalid':
      tone = 'danger';
      title = t('flows.definitionInvalid');
      body =
        notice.other.length === 0 ? (
          t('flows.definitionInvalid.body')
        ) : (
          <ul>
            {notice.other.map((message) => (
              <li key={message}>{message}</li>
            ))}
          </ul>
        );
      break;
    case 'refused':
      tone = 'danger';
      title = notice.text;
      break;
    case 'done':
      tone = 'ok';
      icon = 'check';
      title = notice.text;
      break;
  }

  const live = tone === 'danger' || tone === 'warn' ? 'alert' : 'status';
  return (
    <div className={`banner ${tone === 'ok' ? 'ok' : tone} notice-block flow-notice`} role={live} tabIndex={-1} ref={ref}>
      <Icon name={icon} />
      <div className="grow">
        <b>{title}</b>
        {body === null ? null : typeof body === 'string' ? <p>{body}</p> : body}
      </div>
      {reloadButton ? (
        <button type="button" className="btn sm" onClick={onReload} disabled={busy}>
          <Icon name="refresh" size="xs" />
          {t('flows.reload')}
        </button>
      ) : null}
    </div>
  );
};

type PauseProps = { reason: PauseReason | null; sourceId: string; targetId: string; connections: Connection[]; pausedAt: string | null; children?: ReactNode };

// A paused flow: the reason in words, what it means, and the action that resolves it where the API has one; children
// are the actions that the pause's own endpoints offer (S-051).
function PauseNotice({ reason, sourceId, targetId, connections, pausedAt, children }: PauseProps) {
  let action: ReactNode = null;
  let body: MessageKey = 'flows.pause.unknown.body';
  let icon: IconName = 'alert';
  switch (reason) {
    case 'sourceReauthorization':
    case 'targetReauthorization': {
      const id = reason === 'sourceReauthorization' ? sourceId : targetId;
      body = 'flows.pause.reauthorization.body';
      icon = 'key';
      action = (
        <Link className="btn sm primary" href={reauthorizeHref(id, [])}>
          <Icon name="refresh" size="xs" />
          {t('flows.reauthorize.action')}
        </Link>
      );
      break;
    }
    case 'targetCalendarMissing':
      body = 'flows.pause.targetCalendarMissing.body';
      // A flow's target calendar is not changed on the connection (S-054): the owner restores it in Google and tries
      // again, or deletes the flow; the notice's own action is Try again.
      icon = 'calendar';
      break;
    case 'removalsHeld':
      body = 'flows.pause.removalsHeld.body';
      icon = 'shield';
      break;
    case 'googleQuota':
      body = 'flows.pause.googleQuota.body';
      break;
    case 'definitionNotRunnable':
      body = 'flows.pause.definitionNotRunnable.body';
      break;
  }

  const connection = reason === 'sourceReauthorization' ? sourceId : targetId;
  return (
    <div className="banner warn notice-block flow-pause" role="status">
      <Icon name={icon} />
      <div className="grow">
        <b>{t((reason === null ? undefined : pauseReasons[reason]) ?? 'flows.pause.unknown')}</b>
        <p>
          {t(body, { connection: connectionLabel(connections, connection) })}
          {pausedAt === null ? null : ` ${t('flows.pause.since', { time: formatMoment(pausedAt) })}`}
        </p>
      </div>
      {action === null || children === undefined ? (action ?? children) : (
        <div className="flow-pause-actions">
          {action}
          {children}
        </div>
      )}
    </div>
  );
}
