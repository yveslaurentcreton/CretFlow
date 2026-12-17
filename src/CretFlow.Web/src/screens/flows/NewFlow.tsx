import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { listConnections, type Connection, type Problem } from '../../api/connections';
import { announceFlowsChanged, createFlow, listNodeTypes, listTemplates, type FlowTemplate } from '../../api/flows';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { navigate } from '../../app/router';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t } from '../../messages/messages';
import { InactiveNotice } from '../connections/parts';
import { FlowForm, fieldId, fieldToFocus, unavailableReason } from './FlowForm';
import { connectionLabel, ReauthorizeNotice } from './notices';
import { FailedNotice, LoadingLine } from './parts';
import { checkValues, errorsOfProblem, fieldOrder, limitsOf, settingsOf, valuesOf, type Errors, type FormValues, type Limits } from './values';

type Load = { kind: 'loading' } | { kind: 'ready'; template: FlowTemplate; connections: Connection[]; limits: Limits } | { kind: 'inactive'; problem: Problem } | { kind: 'failed' };

type Blocked = { kind: 'inactive'; problem: Problem; retry: () => void } | { kind: 'failed'; retry: () => void };

type Reauthorize = { connectionId: string; scopes: string[] };

// The template form (S-049): a name, the two connections and the template's settings, prefilled from the defaults.
// It creates a disabled flow and opens its page.
export function NewFlow({ onSessionEnded }: { onSessionEnded: () => void }) {
  const [load, setLoad] = useState<Load>({ kind: 'loading' });
  const [values, setValues] = useState<FormValues | null>(null);
  const [nameTouched, setNameTouched] = useState(false);
  const [errors, setErrors] = useState<Errors>({});
  const [summary, setSummary] = useState<string[] | null>(null);
  const [reauthorize, setReauthorize] = useState<Reauthorize | null>(null);
  const [blocked, setBlocked] = useState<Blocked | null>(null);
  const [busy, setBusy] = useState(false);
  const running = useRef(false);
  const mounted = useRef(true);
  const idPrefix = useId();
  const summaryRef = useRef<HTMLDivElement>(null);
  const noticeRef = useRef<HTMLDivElement>(null);
  const focusAfterRender = useFocusAfterRender();

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const apply = useCallback(
    ([templates, connections, nodeTypes]: [
      Awaited<ReturnType<typeof listTemplates>>,
      Awaited<ReturnType<typeof listConnections>>,
      Awaited<ReturnType<typeof listNodeTypes>>,
    ]) => {
      if (!mounted.current) {
        return;
      }

      setBusy(false);
      if (templates.kind === 'ok' && connections.kind === 'ok' && templates.value.length > 0) {
        const template = templates.value[0];
        // Without the node types the form still works; it checks whole numbers and leaves the ranges to the server.
        setLoad({ kind: 'ready', template, connections: connections.value, limits: nodeTypes.kind === 'ok' ? limitsOf(nodeTypes.value) : {} });
        setValues((current) => current ?? prefilled(template, connections.value));
        return;
      }

      const failed = templates.kind !== 'ok' ? templates : connections;
      if (failed.kind === 'signed-out') {
        onSessionEnded();
      } else if (failed.kind === 'inactive') {
        setLoad({ kind: 'inactive', problem: failed.problem });
      } else {
        setLoad({ kind: 'failed' });
      }
    },
    [onSessionEnded],
  );

  const read = useCallback(() => Promise.all([listTemplates(), listConnections(), listNodeTypes()]).then(apply), [apply]);

  useEffect(() => {
    void read();
  }, [read]);

  // The first field gets the focus once the form is there.
  const ready = load.kind === 'ready';
  useEffect(() => {
    if (ready) {
      focusAfterRender(() => document.getElementById(fieldId(idPrefix, 'name')));
    }
  }, [ready, focusAfterRender, idPrefix]);

  const connections = load.kind === 'ready' ? load.connections : [];

  const change = (patch: Partial<FormValues>) => {
    if (patch.name !== undefined) {
      setNameTouched(true);
    }

    setValues((current) => {
      if (current === null) {
        return current;
      }

      const next = { ...current, ...patch };
      return nameTouched || patch.name !== undefined ? next : { ...next, name: suggestedName(next, connections) };
    });
  };

  const showErrors = (found: Errors, other: string[]) => {
    setErrors(found);
    const hasErrors = Object.keys(found).length > 0;
    setSummary(hasErrors || other.length > 0 ? other : null);
    const first = fieldOrder.find((field) => found[field] !== undefined);
    focusAfterRender(() => (first === undefined ? summaryRef.current : fieldToFocus(idPrefix, first)));
  };

  const refreshConnections = async () => {
    const answer = await listConnections();
    if (mounted.current && answer.kind === 'ok') {
      setLoad((current) => (current.kind === 'ready' ? { ...current, connections: answer.value } : current));
    }
  };

  // One request at a time: a second click while one runs sends nothing. It runs the newest create.
  const latestCreate = useRef<() => Promise<void>>(async () => {});
  const run = useCallback(async () => {
    if (running.current) {
      return;
    }

    running.current = true;
    setBusy(true);
    try {
      await latestCreate.current();
    } finally {
      running.current = false;
      if (mounted.current) {
        setBusy(false);
      }
    }
  }, []);
  const submitAgain = () => void run();

  const create = async () => {
    if (values === null || load.kind !== 'ready') {
      return;
    }

    setReauthorize(null);
    const local = checkValues(values, true, load.limits);
    if (Object.keys(local).length > 0) {
      showErrors(local, []);
      return;
    }

    const answer = await createFlow({
      template: load.template.key,
      name: values.name.trim(),
      sourceConnectionId: values.sourceConnectionId,
      targetConnectionId: values.targetConnectionId,
      settings: settingsOf(values),
    });
    if (!mounted.current) {
      return;
    }

    setBlocked(null);
    switch (answer.kind) {
      case 'ok':
        announceFlowsChanged();
        navigate(`/flows/${answer.value.id}?created=1`);
        return;
      case 'invalid': {
        if (answer.problem.reason === 'noTargetCalendar') {
          showErrors({ targetConnectionId: t('flows.refused.noTargetCalendar', { connection: connectionLabel(connections, answer.problem.connectionId) }) }, []);
          return;
        }

        const { errors: found, other } = errorsOfProblem(answer.problem, load.limits);
        showErrors(found, other.length === 0 && Object.keys(found).length === 0 ? [answer.problem.title ?? t('flows.refused.other')] : other);
        return;
      }
      case 'conflict':
        void refreshConnections();
        refused(answer.problem);
        return;
      case 'signed-out':
        onSessionEnded();
        return;
      case 'inactive':
        setBlocked({ kind: 'inactive', problem: answer.problem, retry: submitAgain });
        return;
      case 'not-found':
      case 'failed':
        setBlocked({ kind: 'failed', retry: submitAgain });
        focusAfterRender(() => noticeRef.current?.querySelector<HTMLElement>('button'));
        return;
    }
  };

  // The refusals of a creation, each in its own words at the field it concerns.
  const refused = (problem: Problem) => {
    const source = connections.find((connection) => connection.id === problem.connectionId);
    switch (problem.reason) {
      case 'sourceInUse':
        showErrors({ sourceConnectionId: t('flows.sourceInUse', { flow: problem.flowName ?? t('flows.route.unknown') }) }, []);
        return;
      case 'connectionNeedsReauthorization': {
        const field = source?.provider === 'google' ? 'targetConnectionId' : 'sourceConnectionId';
        showErrors({ [field]: t('flows.refused.connectionNeedsReauthorization', { connection: connectionLabel(connections, problem.connectionId) }) }, []);
        return;
      }
      case 'reauthorizationRequired':
        if (source?.state === 'pending' || problem.connectionId === null) {
          showErrors({ sourceConnectionId: t('flows.refused.pendingSource', { connection: connectionLabel(connections, problem.connectionId) }) }, []);
        } else {
          setErrors({});
          setSummary(null);
          setReauthorize({ connectionId: problem.connectionId, scopes: problem.scopes });
          focusAfterRender(() => noticeRef.current);
        }

        return;
      default:
        showErrors({}, [problem.title ?? t('flows.refused.other')]);
    }
  };

  useEffect(() => {
    latestCreate.current = create;
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    void run();
  };

  const retryLoad = () => {
    setBusy(true);
    void read();
  };

  const errorCount = Object.keys(errors).length;

  return (
    <div className="page flows flow-new">
      <Link className="flow-back" href="/flows">
        <Icon name="chev-left" size="xs" />
        {t('flows.back')}
      </Link>
      <div className="page-head">
        <div>
          <h1>{t('flows.form.title')}</h1>
          <p>{t('flows.form.intro')}</p>
        </div>
      </div>

      {load.kind === 'loading' ? (
        <LoadingLine text={t('flows.form.loading')} />
      ) : load.kind === 'inactive' ? (
        <InactiveNotice problem={load.problem} onRetry={retryLoad} busy={busy} />
      ) : load.kind === 'failed' ? (
        <FailedNotice text={t('flows.failed.template')} onRetry={retryLoad} busy={busy} />
      ) : blocked?.kind === 'inactive' ? (
        <InactiveNotice problem={blocked.problem} onRetry={blocked.retry} busy={busy} />
      ) : values === null ? null : (
        <>
          {blocked?.kind === 'failed' ? (
            <div ref={noticeRef}>
              <FailedNotice text={t('flows.failed.save')} onRetry={blocked.retry} busy={busy} />
            </div>
          ) : null}
          {reauthorize === null ? null : (
            <ReauthorizeNotice
              ref={noticeRef}
              label={connectionLabel(connections, reauthorize.connectionId)}
              connectionId={reauthorize.connectionId}
              scopes={reauthorize.scopes}
              variant="create"
            />
          )}
          <form className="card flow-form" onSubmit={submit} noValidate aria-describedby={summary === null ? undefined : `${idPrefix}-summary`}>
            {summary === null ? null : (
              <div className="banner danger flow-summary" id={`${idPrefix}-summary`} role="alert" tabIndex={-1} ref={summaryRef}>
                <Icon name="alert" />
                <div className="grow">
                  <b>{errorCount > 0 ? t(errorCount === 1 ? 'flows.form.summary.one' : 'flows.form.summary.many', { count: errorCount }) : t('flows.form.summary.refused')}</b>
                  {summary.length === 0 ? null : (
                    <ul>
                      {summary.map((message) => (
                        <li key={message}>{message}</li>
                      ))}
                    </ul>
                  )}
                </div>
              </div>
            )}
            <FlowForm idPrefix={idPrefix} values={values} onChange={change} errors={errors} connections={connections} flowId={null} withName />
            <footer className="flow-form-foot">
              <span className="hint">{t('flows.form.createsDisabled')}</span>
              <span className="spacer" />
              <Link className="btn ghost" href="/flows">
                {t('flows.form.cancel')}
              </Link>
              <button type="submit" className="btn primary" disabled={busy}>
                {busy ? <span className="spin" aria-hidden="true" /> : <Icon name="plus" size="sm" />}
                {t(busy ? 'flows.form.creating' : 'flows.form.create')}
              </button>
            </footer>
          </form>
        </>
      )}
    </div>
  );
}

// The defaults of the template with the first connections that can be chosen, and a name from them.
function prefilled(template: FlowTemplate, connections: Connection[]): FormValues {
  const source = connections.find((connection) => connection.provider === 'microsoft365' && unavailableReason(connection, null, false) === null);
  const target = connections.find((connection) => connection.provider === 'google' && unavailableReason(connection, null, false) === null);
  const values = valuesOf(template.defaults, '', source?.id ?? '', target?.id ?? '');
  return { ...values, name: suggestedName(values, connections) };
}

// "Contoso → Clients": the source and the target calendar, until the owner types a name of their own.
function suggestedName(values: FormValues, connections: Connection[]): string {
  const source = connections.find((connection) => connection.id === values.sourceConnectionId);
  const target = connections.find((connection) => connection.id === values.targetConnectionId);
  if (source === undefined) {
    return '';
  }

  const to = target?.targetCalendarName ?? target?.label;
  return (to === undefined ? source.label : t('flows.form.name.suggested', { source: source.label, target: to })).slice(0, 60);
}
