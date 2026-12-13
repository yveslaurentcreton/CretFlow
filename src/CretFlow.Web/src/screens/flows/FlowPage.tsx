import { useCallback, useEffect, useId, useRef, useState, type FormEvent, type ReactNode, type Ref } from 'react';
import { listConnections, type ApiAnswer, type Connection, type Problem } from '../../api/connections';
import {
  actionType,
  announceFlowsChanged,
  disableFlow,
  enableFlow,
  getFlow,
  listFlows,
  listNodeTypes,
  runNow,
  saveDefinition,
  triggerType,
  type Flow,
  type FlowState,
  type FlowSummary,
  type PauseReason,
} from '../../api/flows';
import { Icon, type IconName } from '../../app/Icon';
import { Link } from '../../app/Link';
import { replace } from '../../app/router';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { formatMoment } from '../../messages/format';
import { t, type MessageKey } from '../../messages/messages';
import { InactiveNotice } from '../connections/parts';
import { EmptyState } from '../NothingYet';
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

type Loaded = { flow: Flow; summary: FlowSummary | null; connections: Connection[]; limits: Limits; at: number };

type PageState = { kind: 'loading' } | { kind: 'ready' } | { kind: 'inactive'; problem: Problem; retry?: () => void } | { kind: 'failed' } | { kind: 'not-found' };

type Notice =
  | { kind: 'created' }
  | { kind: 'switched'; enabled: boolean }
  | { kind: 'runStarted'; at: string }
  | { kind: 'runInProgress' }
  | { kind: 'noFreeSlot' }
  | { kind: 'flowNotActive'; state: string | null }
  | { kind: 'versionChanged' }
  | { kind: 'flowChanged'; during: 'save' | 'switch' }
  | { kind: 'illegalTransition'; state: string | null }
  | { kind: 'reauthorize'; connectionId: string; scopes: string[]; variant: ReauthorizeVariant }
  | { kind: 'definitionInvalid'; other: string[] }
  | { kind: 'refused'; text: string }
  | { kind: 'failed'; text: MessageKey; retry: () => void };

type Action = 'save' | 'switch' | 'run' | 'load';

// The flow page (S-049): the header with the state, the enabled switch and "Run now"; the facts; a notice for a pause;
// and the template's settings with "Save". The header leaves room for the menu that S-050 adds.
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
  // Every read of the list takes the next number; an answer is shown only when no later read was started, so an answer
  // that was overtaken (a poll sent before a switch) cannot bring back an old state.
  const listReads = useRef(0);
  // "Try again" repeats an action through its own control, so it sends what the page holds now.
  const form = useRef<HTMLFormElement>(null);
  const switchButton = useRef<HTMLButtonElement>(null);
  const focusAfterRender = useFocusAfterRender();
  // An action to repeat once the page is shown again, when its controls are back.
  const [repeat, setRepeat] = useState<{ run: () => void } | null>(null);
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

  // One request at a time: a second click while one runs sends nothing.
  const act = useCallback(async (action: Action, work: () => Promise<void>) => {
    if (running.current) {
      return;
    }

    running.current = true;
    setBusy(action);
    try {
      await work();
    } finally {
      running.current = false;
      if (mounted.current) {
        setBusy(null);
      }
    }
  }, []);

  // Reads the flow, its line of the list and the connections. The form takes the stored settings unless the owner
  // has changed them and keepChanges is set.
  const show = useCallback(
    (
      [flow, flows, connections, nodeTypes]: [ApiAnswer<Flow>, ApiAnswer<FlowSummary[]>, ApiAnswer<Connection[]>, ApiAnswer<{ settingsSchema: unknown }[]>],
      keepChanges: boolean,
      read: number,
    ) => {
      if (!mounted.current) {
        return;
      }

      if (flow.kind !== 'ok' || flows.kind !== 'ok' || connections.kind !== 'ok') {
        const answer = flow.kind !== 'ok' ? flow : flows.kind !== 'ok' ? flows : connections;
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
      const found = flows.value.find((item) => item.id === flowId) ?? null;
      setData((current) => ({
        flow: flow.value,
        summary: read === listReads.current || current === null ? found : current.summary,
        connections: connections.value,
        // Without the node types the form checks whole numbers and leaves the ranges to the server.
        limits: nodeTypes.kind === 'ok' ? limitsOf(nodeTypes.value) : (current?.limits ?? {}),
        at: Date.now(),
      }));
      setSaved(stored);
      setValues((current) => (keepChanges && current !== null ? current : stored));
      setPage({ kind: 'ready' });
    },
    [flowId, onSessionEnded],
  );

  const load = useCallback(
    (keepChanges: boolean) => {
      const read = ++listReads.current;
      return Promise.all([getFlow(flowId), listFlows(), listConnections(), listNodeTypes()]).then((answers) => show(answers, keepChanges, read));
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

  // The state, the counts and a run's progress come from the list, read again while the page is visible.
  const poll = useCallback(async () => {
    const read = ++listReads.current;
    const answer = await listFlows();
    if (!mounted.current || read !== listReads.current) {
      return;
    }

    if (answer.kind === 'ok') {
      const summary = answer.value.find((item) => item.id === flowId);
      if (summary === undefined) {
        setPage({ kind: 'not-found' });
        return;
      }

      setData((current) => (current === null ? current : { ...current, summary, at: Date.now() }));
    } else if (answer.kind === 'signed-out') {
      onSessionEnded();
    } else {
      setData((current) => (current === null ? current : { ...current, at: Date.now() }));
    }
  }, [flowId, onSessionEnded]);

  const summary = data?.summary ?? null;
  const isRunning = summary?.running ?? false;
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
  const state: FlowState = summary?.state ?? flow.state;
  const pauseReason: PauseReason | null = summary === null ? flow.pauseReason : summary.pauseReason;
  const enabled = state === 'active' || state === 'paused';
  const deleting = state === 'deleting';
  const dirty = !sameValues(values, saved);
  const runBlock: MessageKey | null = isRunning
    ? 'flows.runInProgress'
    : state === 'disabled'
      ? 'flows.run.disabled'
      : state === 'paused'
        ? 'flows.run.paused'
        : state === 'deleting'
          ? 'flows.run.deleting'
          : null;
  const stored = settingsOfDefinition(flow.definition);
  const sourceId = connectionOfNode(flow.definition, triggerType);
  const targetId = connectionOfNode(flow.definition, actionType);
  const target = connections.find((connection) => connection.id === targetId);
  const storedCalendar = flow.definition.nodes.find((node) => node.type === actionType)?.settings.calendarName;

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
    const local = checkValues(values, false, limits);
    if (Object.keys(local).length > 0) {
      setErrors(local);
      const first = fieldOrder.find((field) => local[field] !== undefined);
      focusAfterRender(() => (first === undefined ? null : fieldToFocus(idPrefix, first)));
      return;
    }

    const definition = definitionWith(flow.definition, values, connections);
    const answer = await saveDefinition(flow.id, definition, flow.version);
    if (!mounted.current) {
      return;
    }

    switch (answer.kind) {
      case 'ok':
        setErrors({});
        setData((current) => (current === null ? current : { ...current, flow: { ...current.flow, version: answer.value.version, definition, definitionSavedAt: new Date().toISOString() } }));
        setSaved(values);
        setSavedNote(t('flows.saved', { version: answer.value.version }));
        void poll();
        return;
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
            {flow.name}
          </h1>
          <StateBadge
            state={state}
            late={summary?.late ?? false}
            running={isRunning}
            progress={summary?.progress ?? null}
            lastRunAt={summary?.lastRunAt ?? flow.lastRunAt}
            lastSuccessAt={summary?.lastSuccessAt ?? flow.lastSuccessAt}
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
            {busy === 'run' || isRunning ? <span className="spin" aria-hidden="true" /> : <Icon name="play" size="sm" />}
            {t('flows.runNow')}
          </button>
        </div>
      </header>

      <div className="flow-notices" aria-live="polite">
        {notice === null ? null : <PageNotice notice={notice} connections={connections} onReload={reload} busy={busy !== null} ref={noticeRef} />}
      </div>
      {state === 'paused' ? <PauseNotice reason={pauseReason} sourceId={sourceId} targetId={targetId} connections={connections} pausedAt={summary?.pausedAt ?? flow.pausedAt} /> : null}
      {deleting ? (
        <div className="banner info notice-block" role="status">
          <Icon name="info" />
          <div className="grow">{t('flows.page.deleting')}</div>
        </div>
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
            {typeof storedCalendar === 'string' ? storedCalendar : (target?.targetCalendarName ?? t('flows.route.unknown'))}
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
          {state === 'active' && flow.nextDueAt !== null && !isRunning ? <Fact label={t('flows.fact.nextCheck')}>{formatMoment(flow.nextDueAt)}</Fact> : null}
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
        <FlowForm idPrefix={idPrefix} values={values} onChange={(patch) => setValues({ ...values, ...patch })} errors={errors} connections={connections} flowId={flow.id} withName={false} />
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

type PauseProps = { reason: PauseReason | null; sourceId: string; targetId: string; connections: Connection[]; pausedAt: string | null };

// A paused flow: the reason in words, what it means, and the action that resolves it where the API has one.
function PauseNotice({ reason, sourceId, targetId, connections, pausedAt }: PauseProps) {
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
      icon = 'calendar';
      action = (
        <Link className="btn sm" href={`/connections/${targetId}`}>
          <Icon name="calendar" size="xs" />
          {t('flows.pause.chooseCalendar')}
        </Link>
      );
      break;
    case 'removalsHeld':
      body = 'flows.pause.removalsHeld.body';
      icon = 'shield';
      break;
    case 'googleQuota':
      body = 'flows.pause.googleQuota.body';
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
      {action}
    </div>
  );
}
