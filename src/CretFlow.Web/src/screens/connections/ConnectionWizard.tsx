import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import {
  completePastedAuthorization,
  createConnection,
  getAuthorization,
  getConnection,
  getMicrosoft365Setup,
  renameConnection,
  startAuthorization,
  type ApiAnswer,
  type AuthorizationRequest,
  type AuthorizationState,
  type Connection,
  type Microsoft365Setup,
  type Problem,
  type ProviderSettings,
  type RegistrationShape,
  type StartedAuthorization,
} from '../../api/connections';
import { Dialog, focusableIn } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { t, type MessageKey } from '../../messages/messages';
import { AskIt, CopyButton, FailedNotice, FieldError, GuideLink, guideSectionName, InactiveNotice } from './parts';
import { isGuid, whatToAskSection } from './values';

export type WizardStart =
  | { kind: 'add' }
  | { kind: 'reauthorize'; connection: Connection }
  | { kind: 'outcome'; connectionId: string; authorizationId: string };

type WizardProps = {
  start: WizardStart;
  opener: HTMLElement | null;
  onClose: () => void;
  onGone: () => void;
  onInvalidSignIn: () => void;
  onSignedOut: () => void;
  onShowConnection: (id: string) => void;
};

type Step = 1 | 2 | 3 | 4;

type Values = {
  label: string;
  tenantId: string;
  clientId: string;
  shape: RegistrationShape | null;
  secret: string;
  secretExpiresOn: string;
};

type Field = 'label' | 'tenantId' | 'clientId' | 'shape' | 'secret' | 'secretExpiresOn' | 'address';

type Errors = Partial<Record<Field, string>>;

type SignIn =
  | { kind: 'none' }
  | { kind: 'ready'; authorization: StartedAuthorization; waiting: boolean; startedAt: number }
  | { kind: 'failed'; outcome: AuthorizationState }
  | { kind: 'restart'; message: MessageKey };

type Blocked = { kind: 'inactive'; problem: Problem; retry: () => void } | { kind: 'failed'; retry: () => void };

type Load<T> = { kind: 'loading' } | { kind: 'ok'; value: T } | { kind: 'failed' };

const steps: MessageKey[] = ['connections.wizard.step.provider', 'connections.wizard.step.details', 'connections.wizard.step.signIn', 'connections.wizard.step.done'];

const pollInterval = 2000;
const pollLimit = 10 * 60 * 1000;

const serverFields: Record<string, Field> = {
  label: 'label',
  'providerSettings.tenantId': 'tenantId',
  'providerSettings.clientId': 'clientId',
  'providerSettings.shape': 'shape',
  'providerSettings.redirectChoice': 'shape',
  redirectChoice: 'shape',
  secret: 'secret',
  secretExpiresOn: 'secretExpiresOn',
  address: 'address',
};

const fieldOrder: Field[] = ['label', 'tenantId', 'clientId', 'shape', 'secret', 'secretExpiresOn', 'address'];

const emptyValues: Values = { label: '', tenantId: '', clientId: '', shape: null, secret: '', secretExpiresOn: '' };

function valuesOf(connection: Connection): Values {
  return {
    label: connection.label,
    tenantId: connection.providerSettings.tenantId ?? '',
    clientId: connection.providerSettings.clientId,
    shape: connection.providerSettings.shape,
    secret: '',
    secretExpiresOn: connection.secretExpiresOn ?? '',
  };
}

function redirectChoiceOf(shape: RegistrationShape): 'public' | 'localhost' {
  return shape === 'web' ? 'public' : 'localhost';
}

function settingsOf(values: Values, shape: RegistrationShape): ProviderSettings {
  return {
    clientId: values.clientId.trim(),
    tenantId: values.tenantId.trim(),
    shape,
    calendarAccess: null,
    redirectChoice: redirectChoiceOf(shape),
  };
}

function sameId(left: string | null, right: string): boolean {
  return (left ?? '').toLowerCase() === right.trim().toLowerCase();
}

// The Microsoft 365 wizard: Provider, App details, Sign in, Done (S-016). Adding a connection creates it when the app
// details are confirmed and then starts its authorization; a re-authorization sends changed app details with the
// authorization, so they apply only when the sign-in succeeds. The secret stays in this dialog's memory only.
export function ConnectionWizard({ start, opener, onClose, onGone, onInvalidSignIn, onSignedOut, onShowConnection }: WizardProps) {
  const [step, setStep] = useState<Step>(start.kind === 'add' ? 1 : start.kind === 'reauthorize' ? 2 : 3);
  const [connection, setConnection] = useState<Connection | null>(start.kind === 'reauthorize' ? start.connection : null);
  const [values, setValues] = useState<Values>(start.kind === 'reauthorize' ? valuesOf(start.connection) : emptyValues);
  const [errors, setErrors] = useState<Errors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [setup, setSetup] = useState<Load<Microsoft365Setup>>({ kind: 'loading' });
  const [signIn, setSignIn] = useState<SignIn>({ kind: 'none' });
  const [paste, setPaste] = useState({ open: false, value: '', noLongerValid: false });
  const [blocked, setBlocked] = useState<Blocked | null>(null);
  const [busy, setBusy] = useState(false);
  const [loaded, setLoaded] = useState(start.kind !== 'outcome');
  const running = useRef(false);
  const lastRequest = useRef<AuthorizationRequest | null>(null);
  const createdSecret = useRef<string | null>(null);
  const body = useRef<HTMLDivElement>(null);
  const mounted = useRef(true);
  const formId = useId();
  // A retry calls the newest version of the request that could not be answered.
  const later = useRef({
    loadSetup: async () => {},
    beginSignIn: (target: Connection, request: AuthorizationRequest): Promise<void> => Promise.resolve(void [target, request]),
    confirmDetails: async () => {},
    submitPaste: async () => {},
  });

  const mode = start.kind === 'add' ? 'add' : start.kind === 'reauthorize' ? 'reauthorize' : 'outcome';
  const originalShape = mode === 'add' ? null : (connection?.providerSettings.shape ?? null);
  const reason = mode === 'add' ? null : (connection?.reason ?? null);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // One request at a time: a second click while one runs sends nothing.
  const run = useCallback(async (work: () => Promise<void>) => {
    if (running.current) {
      return;
    }

    running.current = true;
    setBusy(true);
    try {
      await work();
    } finally {
      running.current = false;
      if (mounted.current) {
        setBusy(false);
      }
    }
  }, []);

  // The answers every call shares; returns true when the answer was handled here.
  const handleCommon = useCallback(
    (answer: ApiAnswer<unknown>, retry: () => void): boolean => {
      switch (answer.kind) {
        case 'inactive':
          setBlocked({ kind: 'inactive', problem: answer.problem, retry });
          return true;
        case 'signed-out':
          onSignedOut();
          return true;
        case 'not-found':
          onGone();
          return true;
        case 'failed':
          setBlocked({ kind: 'failed', retry });
          return true;
        default:
          return false;
      }
    },
    [onGone, onSignedOut],
  );

  const loadSetup = useCallback(async () => {
    const answer = await getMicrosoft365Setup();
    if (!mounted.current) {
      return;
    }

    if (answer.kind === 'ok') {
      setBlocked(null);
      setSetup({ kind: 'ok', value: answer.value });
      const firstAllowed = answer.value.shapes.find((shape) => shape.allowed)?.name ?? null;
      setValues((current) => (current.shape === null ? { ...current, shape: firstAllowed } : current));
      return;
    }

    if (answer.kind === 'inactive' || answer.kind === 'signed-out') {
      handleCommon(answer, () => void run(() => later.current.loadSetup()));
      return;
    }

    setSetup({ kind: 'failed' });
  }, [handleCommon, run]);

  useEffect(() => {
    void run(loadSetup);
  }, [run, loadSetup]);

  const focusFirstInBody = useCallback(() => {
    window.requestAnimationFrame(() => {
      if (body.current !== null) {
        focusableIn(body.current)[0]?.focus();
      }
    });
  }, []);

  const showErrors = useCallback((found: Errors) => {
    setErrors(found);
    const first = fieldOrder.find((field) => found[field] !== undefined);
    if (first !== undefined) {
      window.requestAnimationFrame(() => document.getElementById(`${formId}-${first}`)?.focus());
    }
  }, [formId]);

  // A validation problem names its fields; the server's messages are shown at them, as sent.
  const showProblem = useCallback(
    (problem: Problem) => {
      const found: Errors = {};
      const other: string[] = [];
      for (const [name, messages] of Object.entries(problem.errors)) {
        const field = serverFields[name];
        if (field === undefined) {
          other.push(...messages);
        } else if (found[field] === undefined && messages.length > 0) {
          found[field] = messages[0];
        }
      }

      setFormError(other.length > 0 ? other.join(' ') : Object.keys(found).length === 0 ? (problem.detail ?? problem.title ?? t('connections.wizard.refused')) : null);
      showErrors(found);
    },
    [showErrors],
  );

  const finish = useCallback(
    async (connectionId: string) => {
      const answer = await getConnection(connectionId);
      if (!mounted.current) {
        return;
      }

      if (answer.kind === 'ok') {
        setConnection(answer.value);
      }

      setSignIn({ kind: 'none' });
      setPaste({ open: false, value: '', noLongerValid: false });
      setStep(4);
      focusFirstInBody();
    },
    [focusFirstInBody],
  );

  const showOutcome = useCallback(
    async (outcome: AuthorizationState) => {
      switch (outcome.status) {
        case 'completed':
          await finish(outcome.connectionId);
          return;
        case 'failed':
          setSignIn({ kind: 'failed', outcome });
          break;
        case 'expired':
          setSignIn({ kind: 'restart', message: 'connections.signIn.expired' });
          break;
        case 'pending':
          setSignIn({ kind: 'restart', message: 'connections.signIn.unfinished' });
          break;
      }

      setStep(3);
      focusFirstInBody();
    },
    [finish, focusFirstInBody],
  );

  // Landing from the provider's redirect: the outcome of that authorization.
  useEffect(() => {
    if (start.kind !== 'outcome') {
      return;
    }

    // Not through run(): the setup facts load at the same time.
    void (async () => {
      const [connectionAnswer, authorizationAnswer] = await Promise.all([getConnection(start.connectionId), getAuthorization(start.connectionId, start.authorizationId)]);
      if (!mounted.current) {
        return;
      }

      if (connectionAnswer.kind === 'ok' && authorizationAnswer.kind === 'ok') {
        setConnection(connectionAnswer.value);
        setValues(valuesOf(connectionAnswer.value));
        setLoaded(true);
        await showOutcome(authorizationAnswer.value);
        return;
      }

      if (connectionAnswer.kind === 'ok' && authorizationAnswer.kind === 'not-found') {
        onInvalidSignIn();
        return;
      }

      const failed = connectionAnswer.kind !== 'ok' ? connectionAnswer : authorizationAnswer;
      handleCommon(failed, () => onClose());
    })();
    // Read once, when the browser lands here.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const beginSignIn = useCallback(
    async (target: Connection, request: AuthorizationRequest) => {
      const answer = await startAuthorization(target.id, request);
      if (!mounted.current) {
        return;
      }

      if (answer.kind === 'ok') {
        lastRequest.current = request;
        setBlocked(null);
        setErrors({});
        setFormError(null);
        setSignIn({ kind: 'ready', authorization: answer.value, waiting: false, startedAt: Date.now() });
        setPaste({ open: answer.value.completion === 'pasteBack', value: '', noLongerValid: false });
        setStep(3);
        focusFirstInBody();
        return;
      }

      if (answer.kind === 'invalid') {
        setStep(2);
        showProblem(answer.problem);
        return;
      }

      handleCommon(answer, () => void run(() => later.current.beginSignIn(target, request)));
    },
    [focusFirstInBody, handleCommon, run, showProblem],
  );

  const restart = () => {
    if (connection === null) {
      return;
    }

    const request = lastRequest.current ?? { redirectChoice: connection.providerSettings.redirectChoice };
    void run(() => beginSignIn(connection, request));
  };

  const checkLocally = (): Errors => {
    const found: Errors = {};
    if (mode === 'add' && values.label.trim() === '') {
      found.label = t('connections.wizard.label.required');
    }

    if (!isGuid(values.tenantId)) {
      found.tenantId = t('connections.wizard.tenant.invalid');
    }

    if (!isGuid(values.clientId)) {
      found.clientId = t('connections.wizard.client.invalid');
    }

    if (values.shape === null) {
      found.shape = t('connections.wizard.shape.required');
    }

    return found;
  };

  // Continue on App details: the form's own checks, then the server's.
  const confirmDetails = async () => {
    const shape = values.shape;
    const local = checkLocally();
    if (Object.keys(local).length > 0 || shape === null) {
      setFormError(null);
      showErrors(local);
      return;
    }

    const secret = shape === 'web' && values.secret !== '' ? values.secret : null;
    const expiresOn = secret !== null && values.secretExpiresOn !== '' ? values.secretExpiresOn : null;
    if (mode === 'add' && connection === null) {
      const answer = await createConnection({
        label: values.label.trim(),
        provider: 'microsoft365',
        providerSettings: settingsOf(values, shape),
        secret,
        secretExpiresOn: shape === 'web' && values.secretExpiresOn !== '' ? values.secretExpiresOn : null,
      });
      if (!mounted.current) {
        return;
      }

      if (answer.kind === 'ok') {
        createdSecret.current = secret;
        setConnection(answer.value);
        await beginSignIn(answer.value, { redirectChoice: redirectChoiceOf(shape) });
        return;
      }

      if (answer.kind === 'invalid') {
        showProblem(answer.problem);
      } else if (answer.kind === 'conflict') {
        setFormError(null);
        showErrors({ label: answer.problem.title ?? t('connections.wizard.refused') });
      } else {
        handleCommon(answer, () => void run(() => later.current.confirmDetails()));
      }

      return;
    }

    if (connection === null) {
      return;
    }

    if (mode === 'add' && values.label.trim() !== connection.label) {
      const renamed = await renameConnection(connection.id, values.label.trim());
      if (!mounted.current) {
        return;
      }

      if (renamed.kind === 'invalid' || renamed.kind === 'conflict') {
        setFormError(null);
        showErrors({ label: renamed.problem.errors.label?.[0] ?? renamed.problem.title ?? t('connections.wizard.refused') });
        return;
      }

      if (renamed.kind !== 'ok') {
        handleCommon(renamed, () => void run(() => later.current.confirmDetails()));
        return;
      }

      setConnection({ ...connection, label: values.label.trim() });
    }

    const stored = connection.providerSettings;
    const settingsChanged = !sameId(stored.tenantId, values.tenantId) || !sameId(stored.clientId, values.clientId) || stored.shape !== shape;
    const newSecret = secret !== null && secret !== createdSecret.current ? secret : null;
    const request: AuthorizationRequest = { redirectChoice: redirectChoiceOf(shape) };
    if (settingsChanged) {
      request.providerSettings = settingsOf(values, shape);
    }

    if (newSecret !== null) {
      request.secret = newSecret;
      request.secretExpiresOn = expiresOn;
    }

    await beginSignIn(connection, request);
  };

  const submitDetails = (event: FormEvent) => {
    event.preventDefault();
    void run(confirmDetails);
  };

  const submitPaste = async () => {
    if (connection === null) {
      return;
    }

    if (paste.value.trim() === '') {
      showErrors({ address: t('connections.paste.required') });
      return;
    }

    const answer = await completePastedAuthorization(connection.id, paste.value);
    if (!mounted.current) {
      return;
    }

    switch (answer.kind) {
      case 'ok':
        setErrors({});
        setPaste((current) => ({ ...current, value: '', noLongerValid: false }));
        await showOutcome(answer.value);
        return;
      case 'invalid':
        showErrors({ address: answer.problem.errors.address?.[0] ?? answer.problem.detail ?? answer.problem.title ?? t('connections.wizard.refused') });
        return;
      case 'conflict':
        setPaste((current) => ({ ...current, noLongerValid: true }));
        showErrors({ address: answer.problem.detail ?? answer.problem.title ?? t('connections.signIn.expired') });
        return;
      default:
        handleCommon(answer, () => void run(() => later.current.submitPaste()));
    }
  };

  // Waiting for an automatic completion: ask every 2 seconds while the page is visible, for at most 10 minutes.
  const waitingFor = step === 3 && signIn.kind === 'ready' && signIn.waiting ? signIn : null;
  useEffect(() => {
    if (waitingFor === null || connection === null) {
      return;
    }

    const { authorization, startedAt } = waitingFor;
    const deadline = Math.min(Date.parse(authorization.expiresAt), startedAt + pollLimit);
    let stopped = false;
    let timer: number | undefined;
    let asking = false;

    const ask = async () => {
      timer = undefined;
      if (stopped || asking) {
        return;
      }

      if (Date.now() >= deadline) {
        setSignIn({ kind: 'restart', message: 'connections.signIn.expired' });
        return;
      }

      if (document.visibilityState !== 'visible') {
        return;
      }

      asking = true;
      const answer = await getAuthorization(connection.id, authorization.authorizationId);
      asking = false;
      if (stopped) {
        return;
      }

      if (answer.kind === 'ok' && answer.value.status !== 'pending') {
        void showOutcome(answer.value);
        return;
      }

      if (answer.kind === 'inactive' || answer.kind === 'signed-out' || answer.kind === 'not-found') {
        handleCommon(answer, () => setSignIn({ ...waitingFor, startedAt: waitingFor.startedAt }));
        return;
      }

      timer = window.setTimeout(() => void ask(), pollInterval);
    };

    const onVisibility = () => {
      if (document.visibilityState === 'visible' && timer === undefined) {
        void ask();
      }
    };

    timer = window.setTimeout(() => void ask(), pollInterval);
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      stopped = true;
      window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [waitingFor, connection, handleCommon, showOutcome]);

  useEffect(() => {
    later.current = { loadSetup, beginSignIn, confirmDetails, submitPaste };
  });

  const retryBlocked = () => {
    if (blocked === null) {
      return;
    }

    const { retry } = blocked;
    setBlocked(null);
    retry();
  };

  // Landing from the redirect, a connection that never completed a sign-in is being added; a completed sign-in no
  // longer says which it was, so the dialog is named after the connection.
  const title =
    mode === 'add' || (mode === 'outcome' && connection?.state === 'pending')
      ? t('connections.wizard.title.add')
      : mode === 'reauthorize' || (mode === 'outcome' && connection !== null && step !== 4)
        ? t('connections.wizard.title.reauthorize')
        : (connection?.label ?? t('connections.wizard.title.result'));
  const permissions = setup.kind === 'ok' ? setup.value.permissions.map((permission) => permission.name) : [];
  const firstStep = mode === 'add' ? 1 : 2;

  let content;
  if (blocked !== null) {
    content =
      blocked.kind === 'inactive' ? <InactiveNotice problem={blocked.problem} onRetry={retryBlocked} busy={busy} /> : <FailedNotice onRetry={retryBlocked} busy={busy} />;
  } else if (!loaded) {
    content = (
      <p className="wizard-loading" role="status">
        {t('connections.loading')}
      </p>
    );
  } else if (step === 1) {
    content = <ProviderStep />;
  } else if (step === 2) {
    content = (
      <form id={formId} onSubmit={submitDetails} noValidate>
        <AppDetailsStep
          formId={formId}
          mode={mode}
          values={values}
          errors={errors}
          formError={formError}
          setup={setup}
          originalShape={originalShape}
          reason={reason}
          onChange={(change) => {
            setValues((current) => ({ ...current, ...change }));
            setErrors((current) => clearFixed(current, { ...values, ...change }));
          }}
          onBlurId={(field) => {
            const value = values[field];
            if (value.trim() !== '' && !isGuid(value)) {
              setErrors((current) => ({ ...current, [field]: t(field === 'tenantId' ? 'connections.wizard.tenant.invalid' : 'connections.wizard.client.invalid') }));
            }
          }}
          onRetrySetup={() => void run(loadSetup)}
          busy={busy}
        />
      </form>
    );
  } else if (step === 3) {
    content = (
      <SignInStep
        formId={formId}
        mode={mode}
        signIn={signIn}
        paste={paste}
        error={errors.address}
        permissions={permissions}
        busy={busy}
        onSignInOpened={() => setSignIn((current) => (current.kind === 'ready' && !current.waiting ? { ...current, waiting: true } : current))}
        onPasteToggle={(open) => setPaste((current) => ({ ...current, open }))}
        onPasteChange={(value) => {
          setPaste((current) => ({ ...current, value }));
          setErrors((current) => ({ ...current, address: undefined }));
        }}
        onPaste={() => void run(submitPaste)}
        onRestart={restart}
        onShowConnection={onShowConnection}
      />
    );
  } else {
    content = <DoneStep connection={connection} values={values} />;
  }

  const canContinue = blocked === null && loaded && !busy;
  return (
    <Dialog title={title} badge={t('connections.provider.microsoft365')} onClose={onClose} opener={opener}>
      {() => (
        <>
          <ol className="stepper">
            {steps.map((key, index) => {
              const number = (index + 1) as Step;
              const done = number < step;
              return (
                <li key={key} className={done ? 'done' : number === step ? 'current' : undefined} aria-current={number === step ? 'step' : undefined}>
                  <span className="n">{done ? <Icon name="check" size="xs" /> : number}</span>
                  <span>{t(key)}</span>
                  {done ? <span className="sr-only">{t('connections.wizard.step.completed')}</span> : null}
                </li>
              );
            })}
          </ol>
          <div className="body" ref={body}>
            {content}
          </div>
          <footer>
            {step > firstStep && step < 4 && blocked === null && loaded ? (
              <button type="button" className="btn ghost" onClick={() => setStep((step - 1) as Step)} disabled={busy}>
                <Icon name="chev-left" size="sm" />
                {t('connections.wizard.back')}
              </button>
            ) : null}
            <span className="spacer" />
            <span className="xsmall muted">{t('connections.wizard.stepOf', { step, count: steps.length })}</span>
            {step === 1 ? (
              <button type="button" className="btn primary" onClick={() => setStep(2)} disabled={!canContinue}>
                {t('connections.wizard.continue')}
                <Icon name="arrow-right" size="sm" />
              </button>
            ) : step === 2 ? (
              <button type="submit" form={formId} className="btn primary" disabled={!canContinue || setup.kind !== 'ok'}>
                {busy ? <span className="spin" aria-hidden="true" /> : null}
                {t('connections.wizard.continue')}
                <Icon name="arrow-right" size="sm" />
              </button>
            ) : step === 3 ? (
              <button type="button" className="btn primary" disabled>
                {t('connections.wizard.continue')}
                <Icon name="arrow-right" size="sm" />
              </button>
            ) : (
              <button type="button" className="btn primary" onClick={onClose}>
                <Icon name="check" size="sm" />
                {t('connections.wizard.done')}
              </button>
            )}
          </footer>
        </>
      )}
    </Dialog>
  );
}

// A field's message goes once the value is right; the server's message on another field stays.
function clearFixed(errors: Errors, values: Values): Errors {
  const next = { ...errors };
  if (next.label !== undefined && values.label.trim() !== '') {
    delete next.label;
  }

  if (next.tenantId !== undefined && isGuid(values.tenantId)) {
    delete next.tenantId;
  }

  if (next.clientId !== undefined && isGuid(values.clientId)) {
    delete next.clientId;
  }

  if (next.shape !== undefined && values.shape !== null) {
    delete next.shape;
  }

  if (next.secret !== undefined && values.secret !== '') {
    delete next.secret;
  }

  return next;
}

function ProviderStep() {
  const groupLabel = useId();
  return (
    <>
      <p className="small muted step-intro">{t('connections.wizard.provider.intro')}</p>
      <div className="provider-pick" role="radiogroup" aria-labelledby={groupLabel}>
        <span className="sr-only" id={groupLabel}>
          {t('connections.wizard.provider.label')}
        </span>
        <label>
          <input type="radio" name="provider" value="microsoft365" defaultChecked />
          <span className="prov lg">
            <Icon name="ms" />
          </span>
          <span>
            <b>{t('connections.provider.microsoft365')}</b>
            <small>{t('connections.wizard.provider.microsoft365')}</small>
            <small className="provider-where">{t('connections.wizard.provider.microsoft365.where')}</small>
          </span>
        </label>
        <label className="disabled">
          <input type="radio" name="provider" value="google" disabled />
          <span className="prov lg">
            <Icon name="google" />
          </span>
          <span>
            <b>{t('connections.provider.google')}</b>
            <small>{t('connections.wizard.provider.google')}</small>
            <small className="provider-where">{t('connections.wizard.provider.google.notYet')}</small>
          </span>
        </label>
      </div>
    </>
  );
}

type AppDetailsProps = {
  formId: string;
  mode: 'add' | 'reauthorize' | 'outcome';
  values: Values;
  errors: Errors;
  formError: string | null;
  setup: Load<Microsoft365Setup>;
  originalShape: RegistrationShape | null;
  reason: string | null;
  onChange: (change: Partial<Values>) => void;
  onBlurId: (field: 'tenantId' | 'clientId') => void;
  onRetrySetup: () => void;
  busy: boolean;
};

function AppDetailsStep({ formId, mode, values, errors, formError, setup, originalShape, reason, onChange, onBlurId, onRetrySetup, busy }: AppDetailsProps) {
  const id = (field: Field) => `${formId}-${field}`;
  const describedBy = (field: Field, hint: boolean) => [errors[field] === undefined ? null : `${id(field)}-error`, hint ? `${id(field)}-hint` : null].filter((part) => part !== null).join(' ') || undefined;
  const shapes = setup.kind === 'ok' ? setup.value.shapes : [];
  const chosen = shapes.find((shape) => shape.name === values.shape);
  const reauthorizing = mode !== 'add';
  const secretRequired = reauthorizing && values.shape === 'web' && (reason === 'keysMissing' || originalShape !== 'web');
  const shapeLabel = `${formId}-shape-label`;

  return (
    <div className="wiz-cols">
      <div>
        {reauthorizing ? <p className="hint step-intro">{t('connections.wizard.reauthorize.intro')}</p> : null}
        <div className="field">
          <label htmlFor={id('label')}>{t('connections.wizard.label')}</label>
          <input
            id={id('label')}
            className={errors.label === undefined ? 'input' : 'input invalid'}
            value={values.label}
            onChange={(event) => onChange({ label: event.target.value })}
            readOnly={reauthorizing}
            aria-invalid={errors.label === undefined ? undefined : true}
            aria-describedby={describedBy('label', true)}
            autoComplete="off"
            maxLength={100}
          />
          <FieldError id={`${id('label')}-error`} message={errors.label} />
          <span className="hint" id={`${id('label')}-hint`}>
            {reauthorizing ? t('connections.wizard.label.reauthorizeHint') : t('connections.wizard.label.hint')}
          </span>
        </div>
        <div className="field">
          <label htmlFor={id('tenantId')}>{t('connections.wizard.tenant')}</label>
          <input
            id={id('tenantId')}
            className={errors.tenantId === undefined ? 'input mono' : 'input mono invalid'}
            value={values.tenantId}
            onChange={(event) => onChange({ tenantId: event.target.value })}
            onBlur={() => onBlurId('tenantId')}
            placeholder={t('connections.wizard.guidPlaceholder')}
            aria-invalid={errors.tenantId === undefined ? undefined : true}
            aria-describedby={describedBy('tenantId', true)}
            autoComplete="off"
            spellCheck={false}
          />
          <FieldError id={`${id('tenantId')}-error`} message={errors.tenantId} />
          <span className="hint" id={`${id('tenantId')}-hint`}>
            {t('connections.wizard.tenant.hint')}
          </span>
        </div>
        <div className="field">
          <label htmlFor={id('clientId')}>{t('connections.wizard.client')}</label>
          <input
            id={id('clientId')}
            className={errors.clientId === undefined ? 'input mono' : 'input mono invalid'}
            value={values.clientId}
            onChange={(event) => onChange({ clientId: event.target.value })}
            onBlur={() => onBlurId('clientId')}
            placeholder={t('connections.wizard.guidPlaceholder')}
            aria-invalid={errors.clientId === undefined ? undefined : true}
            aria-describedby={describedBy('clientId', true)}
            autoComplete="off"
            spellCheck={false}
          />
          <FieldError id={`${id('clientId')}-error`} message={errors.clientId} />
          <span className="hint" id={`${id('clientId')}-hint`}>
            {t('connections.wizard.client.hint')}
          </span>
        </div>
        <div className="field">
          <span className="field-label" id={shapeLabel}>
            {t('connections.wizard.shape')}
          </span>
          <div className="choice" role="radiogroup" aria-labelledby={shapeLabel} aria-describedby={errors.shape === undefined ? undefined : `${id('shape')}-error`}>
            {shapes.map((shape, index) => (
              <label key={shape.name} className={shape.allowed ? undefined : 'disabled'}>
                <input
                  type="radio"
                  name={`${formId}-shape`}
                  id={index === 0 ? id('shape') : undefined}
                  value={shape.name}
                  checked={values.shape === shape.name}
                  disabled={!shape.allowed}
                  onChange={() => onChange({ shape: shape.name })}
                />
                <b>{t(shape.name === 'web' ? 'connections.wizard.shape.web' : 'connections.wizard.shape.public')}</b>
                <small>
                  {shape.allowed
                    ? t(shape.name === 'web' ? 'connections.wizard.shape.web.hint' : shape.completion === 'automatic' ? 'connections.wizard.shape.public.automatic' : 'connections.wizard.shape.public.hint')
                    : t('connections.wizard.shape.notAllowed', { reason: shape.notAllowedReason ?? '' })}
                </small>
              </label>
            ))}
          </div>
          <FieldError id={`${id('shape')}-error`} message={errors.shape} />
        </div>
        {values.shape === 'web' ? (
          <>
            <div className="grid-2 secret-fields">
              <div className="field">
                <label htmlFor={id('secret')}>{t('connections.wizard.secret')}</label>
                <input
                  id={id('secret')}
                  className={errors.secret === undefined ? 'input mono' : 'input mono invalid'}
                  type="password"
                  value={values.secret}
                  onChange={(event) => onChange({ secret: event.target.value })}
                  placeholder={reauthorizing && !secretRequired ? t('connections.wizard.secret.keepPlaceholder') : t('connections.wizard.secret.placeholder')}
                  aria-invalid={errors.secret === undefined ? undefined : true}
                  aria-describedby={describedBy('secret', false) === undefined ? `${formId}-secret-hint` : `${describedBy('secret', false)} ${formId}-secret-hint`}
                  autoComplete="new-password"
                  spellCheck={false}
                />
              </div>
              <div className="field">
                <label htmlFor={id('secretExpiresOn')}>{t('connections.wizard.expiresOn')}</label>
                <input
                  id={id('secretExpiresOn')}
                  className={errors.secretExpiresOn === undefined ? 'input' : 'input invalid'}
                  type="date"
                  value={values.secretExpiresOn}
                  onChange={(event) => onChange({ secretExpiresOn: event.target.value })}
                  aria-invalid={errors.secretExpiresOn === undefined ? undefined : true}
                  aria-describedby={describedBy('secretExpiresOn', false) === undefined ? `${formId}-secret-hint` : `${describedBy('secretExpiresOn', false)} ${formId}-secret-hint`}
                />
              </div>
            </div>
            <FieldError id={`${id('secret')}-error`} message={errors.secret} />
            <FieldError id={`${id('secretExpiresOn')}-error`} message={errors.secretExpiresOn} />
            <p className="hint secret-hint" id={`${formId}-secret-hint`}>
              {reauthorizing ? `${t(secretRequired ? 'connections.wizard.secret.required' : 'connections.wizard.secret.keep')} ` : ''}
              {t('connections.wizard.expiresOn.hint')}
            </p>
          </>
        ) : values.shape === 'public' ? (
          <p className="hint shape-note">{t(chosen?.completion === 'automatic' ? 'connections.wizard.noSecret.automatic' : 'connections.wizard.noSecret')}</p>
        ) : null}
        {formError === null ? null : (
          <p className="form-error" role="alert">
            {formError}
          </p>
        )}
      </div>
      <SetupPanel setup={setup} shape={values.shape} onRetry={onRetrySetup} busy={busy} />
    </div>
  );
}

function SetupPanel({ setup, shape, onRetry, busy }: { setup: Load<Microsoft365Setup>; shape: RegistrationShape | null; onRetry: () => void; busy: boolean }) {
  const redirectHint = useId();
  if (setup.kind === 'loading') {
    return (
      <div className="register" role="status">
        <p className="hint">{t('connections.loading')}</p>
      </div>
    );
  }

  if (setup.kind === 'failed') {
    return (
      <div className="register">
        <FailedNotice onRetry={onRetry} busy={busy} />
      </div>
    );
  }

  const facts = setup.value.shapes.find((candidate) => candidate.name === shape) ?? setup.value.shapes.find((candidate) => candidate.allowed);
  const permissions = setup.value.permissions;
  return (
    <section className="register" aria-labelledby={`${redirectHint}-title`}>
      <h3 id={`${redirectHint}-title`}>
        <Icon name="ms" size="sm" />
        {t('connections.setup.title')}
      </h3>
      <div className="where">{t('connections.setup.where')}</div>
      {facts === undefined ? null : (
        <div className="field">
          <span className="field-label">{t('connections.setup.redirect', { platform: facts.platform })}</span>
          <div className="copy-field">
            <code>
              {facts.redirectUri.split(/(?<=[^/]\/)(?=[^/])/).map((part, index) => (
                <span key={index}>
                  {index === 0 ? null : <wbr />}
                  {part}
                </span>
              ))}
            </code>
            <CopyButton text={facts.redirectUri} label={t('connections.copy')} describedBy={`${redirectHint}-label`} />
            <span className="sr-only" id={`${redirectHint}-label`}>
              {t('connections.setup.redirectCopy')}
            </span>
          </div>
          <span className="hint">{t(facts.name === 'web' ? 'connections.setup.redirect.web' : 'connections.setup.redirect.public')}</span>
        </div>
      )}
      <div className="field">
        <span className="field-label">{t('connections.setup.permissions')}</span>
        <ul className="perms">
          {permissions.map((permission) => (
            <li key={permission.name}>
              <code>{permission.name}</code>
              <span className="badge accent plain">{t('connections.setup.required')}</span>
              <span>{permission.meaning}</span>
            </li>
          ))}
        </ul>
        <span className="hint">{t('connections.setup.permissions.hint')}</span>
      </div>
      <AskIt open={false} permissions={permissions.map((permission) => permission.name)} />
      <p className="hint guide-line">
        <Icon name="book" size="xs" />
        <span>
          {t('connections.setup.guide.before')}
          <GuideLink section="registration">{t('connections.setup.guide.link')}</GuideLink>
          {t('connections.setup.guide.after')}
        </span>
      </p>
    </section>
  );
}

type SignInStepProps = {
  formId: string;
  mode: 'add' | 'reauthorize' | 'outcome';
  signIn: SignIn;
  paste: { open: boolean; value: string; noLongerValid: boolean };
  error: string | undefined;
  permissions: string[];
  busy: boolean;
  onSignInOpened: () => void;
  onPasteToggle: (open: boolean) => void;
  onPasteChange: (value: string) => void;
  onPaste: () => void;
  onRestart: () => void;
  onShowConnection: (id: string) => void;
};

function SignInStep({ formId, mode, signIn, paste, error, permissions, busy, onSignInOpened, onPasteToggle, onPasteChange, onPaste, onRestart, onShowConnection }: SignInStepProps) {
  if (signIn.kind === 'failed') {
    return <SignInError outcome={signIn.outcome} permissions={permissions} busy={busy} onRetry={onRestart} onShowConnection={onShowConnection} />;
  }

  if (signIn.kind === 'restart' || signIn.kind === 'none') {
    return (
      <div className="signin-box">
        <span className="big-icon">
          <Icon name="refresh" />
        </span>
        <h3>{t(signIn.kind === 'restart' ? signIn.message : 'connections.signIn.unfinished')}</h3>
        <button type="button" className="btn primary" onClick={onRestart} disabled={busy}>
          <Icon name="refresh" size="sm" />
          {t('connections.signIn.startAgain')}
        </button>
      </div>
    );
  }

  const { authorization, waiting } = signIn;
  const pasteBack = authorization.completion === 'pasteBack';
  const pasteId = `${formId}-address`;
  return (
    <div className="signin-box">
      <span className="big-icon">
        <Icon name="ms" />
      </span>
      <h3>{t(mode === 'add' ? 'connections.signIn.title' : 'connections.signIn.titleAgain')}</h3>
      <p className="small muted signin-text">{t(pasteBack ? 'connections.signIn.pasteBack' : 'connections.signIn.automatic')}</p>
      <a className="btn primary" href={authorization.authorizationUrl} target="_blank" rel="noopener noreferrer" onClick={onSignInOpened} onAuxClick={onSignInOpened}>
        {waiting && !pasteBack ? <span className="spin" aria-hidden="true" /> : <Icon name="external" size="sm" />}
        {t(waiting && !pasteBack ? 'connections.signIn.waiting' : 'connections.signIn.open')}
      </a>
      {waiting && !pasteBack ? (
        <p className="sr-only" role="status">
          {t('connections.signIn.waiting')}
        </p>
      ) : null}
      <details className="more paste" open={paste.open} onToggle={(event) => onPasteToggle(event.currentTarget.open)}>
        <summary>{t(pasteBack ? 'connections.paste.summary' : 'connections.paste.notBack')}</summary>
        <form
          className="field paste-field"
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            onPaste();
          }}
        >
          <label htmlFor={pasteId}>{t('connections.paste.label')}</label>
          <div className="row">
            <input
              id={pasteId}
              className={error === undefined ? 'input mono' : 'input mono invalid'}
              value={paste.value}
              onChange={(event) => onPasteChange(event.target.value)}
              placeholder={t('connections.paste.placeholder', { redirectUri: authorization.redirectUri })}
              aria-invalid={error === undefined ? undefined : true}
              aria-describedby={error === undefined ? `${pasteId}-hint` : `${pasteId}-error ${pasteId}-hint`}
              autoComplete="off"
              spellCheck={false}
            />
            <button type="submit" className="btn" disabled={busy}>
              {busy ? <span className="spin" aria-hidden="true" /> : null}
              {t('connections.paste.complete')}
            </button>
          </div>
          <FieldError id={`${pasteId}-error`} message={error} />
          {paste.noLongerValid ? (
            <div>
              <button type="button" className="btn sm" onClick={onRestart} disabled={busy}>
                <Icon name="refresh" size="xs" />
                {t('connections.signIn.startAgain')}
              </button>
            </div>
          ) : null}
          <span className="hint" id={`${pasteId}-hint`}>
            {t('connections.paste.hint')}
          </span>
        </form>
      </details>
    </div>
  );
}

function SignInError({
  outcome,
  permissions,
  busy,
  onRetry,
  onShowConnection,
}: {
  outcome: AuthorizationState;
  permissions: string[];
  busy: boolean;
  onRetry: () => void;
  onShowConnection: (id: string) => void;
}) {
  const fromProvider = outcome.reason === 'providerError';
  const code = outcome.providerCode ?? outcome.providerError;
  const known = outcome.explanation !== null;
  const section = fromProvider ? (outcome.guideSection ?? 'troubleshooting') : null;
  const copyText = known
    ? t('connections.error.copy', { code: code ?? '', explanation: outcome.explanation ?? '', action: outcome.action ?? '', permissions: permissions.join(', ') })
    : t('connections.error.copyUnknown', { code: code ?? '', description: outcome.description ?? '', permissions: permissions.join(', ') });

  return (
    <div className="signin-box err" role="alert">
      <span className="big-icon err">
        <Icon name="alert" />
      </span>
      <h3>{t(fromProvider ? 'connections.error.refused' : 'connections.error.notCompleted')}</h3>
      {code === null && !known ? null : (
        <p className="error-head">
          {code === null ? null : <span className="chip">{code}</span>}
          {known ? <b>{outcome.explanation}</b> : null}
        </p>
      )}
      {known ? (
        outcome.action === null ? null : <p className="small error-text">{outcome.action}</p>
      ) : (
        <p className="small error-text">{t('connections.error.providerSaid', { description: outcome.description ?? code ?? '' })}</p>
      )}
      {section === null ? null : (
        <p className="small guide-line">
          <Icon name="book" size="xs" />
          <span>
            {t('connections.error.guide')}
            <GuideLink section={section}>{guideSectionName(section)}</GuideLink>
          </span>
        </p>
      )}
      <div className="row error-actions">
        <button type="button" className="btn primary" onClick={onRetry} disabled={busy}>
          <Icon name="refresh" size="sm" />
          {t('connections.error.tryAgain')}
        </button>
        {outcome.reason === 'duplicateAccount' && outcome.detail !== null ? (
          <button type="button" className="btn" onClick={() => onShowConnection(outcome.detail ?? '')}>
            {t('connections.error.showExisting')}
          </button>
        ) : null}
        {fromProvider ? <CopyButton text={copyText} label={t('connections.error.copyForIt')} /> : null}
      </div>
      {fromProvider && known ? (
        <div className="ask-wrap">
          <AskIt open={outcome.guideSection === whatToAskSection} permissions={permissions} />
        </div>
      ) : null}
    </div>
  );
}

function DoneStep({ connection, values }: { connection: Connection | null; values: Values }) {
  const label = connection?.label ?? values.label;
  const tenant = connection?.providerSettings.tenantId ?? values.tenantId;
  return (
    <div className="signin-box ok" role="status">
      <span className="big-icon ok">
        <Icon name="check" />
      </span>
      <h3>{t('connections.done.title', { label })}</h3>
      <p className="small">
        {connection?.accountName == null ? t('connections.done.noAccount') : t('connections.done.account', { account: connection.accountName })}{' '}
        <span className="mono">{tenant}</span>
        {t('connections.done.after')}
      </p>
    </div>
  );
}
