import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import {
  completePastedAuthorization,
  createConnection,
  getAuthorization,
  getConnection,
  getGoogleSetup,
  getMicrosoft365Setup,
  renameConnection,
  startAuthorization,
  type ApiAnswer,
  type AuthorizationRequest,
  type AuthorizationState,
  type CalendarDetail,
  type Connection,
  type GoogleSetup,
  type Microsoft365Setup,
  type Problem,
  type RegistrationShape,
} from '../../api/connections';
import { Dialog, focusableIn } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t, type MessageKey } from '../../messages/messages';
import { UseButton, useCalendarChoice } from './CalendarStep';
import { checkGoogle, firstAllowedRedirect, GoogleDetails } from './GoogleSteps';
import { checkMicrosoft365, Microsoft365Details, Microsoft365Done } from './Microsoft365Steps';
import { FailedNotice, InactiveNotice } from './parts';
import { SignInStep, type Paste, type SignIn } from './SignInStep';
import { isGuid, type Provider } from './values';
import {
  emptyValues,
  fieldOf,
  fieldOrder,
  hasSecretField,
  redirectChoiceOf,
  settingsChanged,
  settingsOf,
  valuesOf,
  type Errors,
  type Load,
  type Mode,
  type Values,
} from './wizardValues';

export type WizardStart =
  | { kind: 'add' }
  | { kind: 'reauthorize'; connection: Connection; calendarDetail?: CalendarDetail }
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

type Blocked = { kind: 'inactive'; problem: Problem; retry: () => void } | { kind: 'failed'; retry: () => void };

// Microsoft 365 ends with the connected account; Google ends with the target calendar.
const steps: Record<Provider, MessageKey[]> = {
  microsoft365: ['connections.wizard.step.provider', 'connections.wizard.step.details', 'connections.wizard.step.signIn', 'connections.wizard.step.done'],
  google: ['connections.wizard.step.provider', 'connections.wizard.step.details', 'connections.wizard.step.signIn', 'connections.wizard.step.calendar'],
};

const pollInterval = 2000;
const pollLimit = 10 * 60 * 1000;

function providerOf(connection: Connection): Provider {
  return connection.provider === 'google' ? 'google' : 'microsoft365';
}

// The wizard for both providers: Provider, App details, Sign in, and Done (Microsoft 365, S-016) or Calendar (Google,
// S-042). Adding a connection creates it when the app details are confirmed and then starts its authorization; a
// re-authorization sends changed app details with the authorization, so they apply only when the sign-in succeeds.
// The secret stays in this dialog's memory only.
export function ConnectionWizard({ start, opener, onClose, onGone, onInvalidSignIn, onSignedOut, onShowConnection }: WizardProps) {
  const [mode, setMode] = useState<Mode>(start.kind);
  const [provider, setProvider] = useState<Provider | null>(start.kind === 'add' ? 'microsoft365' : start.kind === 'reauthorize' ? providerOf(start.connection) : null);
  const [step, setStep] = useState<Step>(start.kind === 'add' ? 1 : start.kind === 'reauthorize' ? 2 : 3);
  const [connection, setConnection] = useState<Connection | null>(start.kind === 'reauthorize' ? start.connection : null);
  const [values, setValues] = useState<Values>(start.kind === 'reauthorize' ? valuesOf(start.connection) : emptyValues);
  const [errors, setErrors] = useState<Errors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [microsoftSetup, setMicrosoftSetup] = useState<Load<Microsoft365Setup>>({ kind: 'loading' });
  const [googleSetup, setGoogleSetup] = useState<Load<GoogleSetup>>({ kind: 'loading' });
  const [signIn, setSignIn] = useState<SignIn>({ kind: 'none' });
  const [paste, setPaste] = useState<Paste>({ open: false, value: '', noLongerValid: false });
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
    retrySetup: (which: Provider): void => void which,
    beginSignIn: (target: Connection, request: AuthorizationRequest): Promise<void> => Promise.resolve(void [target, request]),
    confirmDetails: async () => {},
    submitPaste: async () => {},
    reauthorize: async () => {},
  });

  const originalShape = mode === 'add' ? null : (connection?.providerSettings.shape ?? null);
  const reason = mode === 'add' ? null : (connection?.reason ?? null);
  const shown: Provider = provider ?? 'microsoft365';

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

  // The setup facts of a provider, read when it is chosen. A read needs no single flight and waits for nothing else:
  // each answer sets its own provider's facts, so switching the provider during a read loses nothing.
  const shownRef = useRef<Provider | null>(provider);
  useEffect(() => {
    shownRef.current = provider;
  }, [provider]);
  const showSetup = useCallback(
    (which: Provider, answer: ApiAnswer<unknown>) => {
      if (!mounted.current) {
        return;
      }

      if (answer.kind === 'ok') {
        if (which === 'google') {
          const setup = answer.value as GoogleSetup;
          setGoogleSetup({ kind: 'ok', value: setup });
          if (shownRef.current === 'google') {
            setValues((current) => preselect('google', current, setup));
          }
        } else {
          const setup = answer.value as Microsoft365Setup;
          setMicrosoftSetup({ kind: 'ok', value: setup });
          if (shownRef.current === 'microsoft365') {
            setValues((current) => preselect('microsoft365', current, setup));
          }
        }

        return;
      }

      (which === 'google' ? setGoogleSetup : setMicrosoftSetup)({ kind: 'failed' });
      if (answer.kind === 'inactive' || answer.kind === 'signed-out') {
        handleCommon(answer, () => later.current.retrySetup(which));
      }
    },
    [handleCommon],
  );

  const loadSetup = useCallback(
    (which: Provider) => {
      const read: Promise<ApiAnswer<unknown>> = which === 'google' ? getGoogleSetup() : getMicrosoft365Setup();
      return read.then((answer) => showSetup(which, answer));
    },
    [showSetup],
  );

  // A read asked again: its provider shows "loading" until the answer.
  const retrySetup = (which: Provider) => {
    (which === 'google' ? setGoogleSetup : setMicrosoftSetup)({ kind: 'loading' });
    void loadSetup(which);
  };

  const setupOfProvider = provider === 'google' ? googleSetup : microsoftSetup;
  useEffect(() => {
    if (provider !== null && setupOfProvider.kind === 'loading') {
      void loadSetup(provider);
    }
    // Read when the provider is known or changes; a failed read is asked again by its own button.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [provider]);

  // The focus moves once React has rendered the step or the errors that were set together with the request, and not
  // at the next frame: a frame can come before that render, while the body still shows the step before, whose
  // controls are about to go.
  const focusAfterRender = useFocusAfterRender();
  const focusFirstInBody = useCallback(() => focusAfterRender(() => (body.current === null ? null : focusableIn(body.current)[0])), [focusAfterRender]);

  const showErrors = useCallback(
    (found: Errors) => {
      setErrors(found);
      const first = fieldOrder.find((field) => found[field] !== undefined);
      if (first !== undefined) {
        focusAfterRender(() => document.getElementById(`${formId}-${first}`));
      }
    },
    [focusAfterRender, formId],
  );

  // A validation problem names its fields; the server's messages are shown at them, as sent.
  const showProblem = useCallback(
    (problem: Problem) => {
      const found: Errors = {};
      const other: string[] = [];
      for (const [name, messages] of Object.entries(problem.errors)) {
        const field = fieldOf(name, shown);
        if (field === undefined) {
          other.push(...messages);
        } else if (found[field] === undefined && messages.length > 0) {
          found[field] = messages[0];
        }
      }

      setFormError(other.length > 0 ? other.join(' ') : Object.keys(found).length === 0 ? (problem.detail ?? problem.title ?? t('connections.wizard.refused')) : null);
      showErrors(found);
    },
    [showErrors, shown],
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

    void (async () => {
      const [connectionAnswer, authorizationAnswer] = await Promise.all([getConnection(start.connectionId), getAuthorization(start.connectionId, start.authorizationId)]);
      if (!mounted.current) {
        return;
      }

      if (connectionAnswer.kind === 'ok' && authorizationAnswer.kind === 'ok') {
        setConnection(connectionAnswer.value);
        setProvider(providerOf(connectionAnswer.value));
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

      if (answer.kind === 'conflict') {
        // Flows that mirror the connection at the detail level Full keep it from going back to Calendars.ReadBasic.
        setStep(2);
        setFormError(
          answer.problem.reason === 'fullDetailInUse'
            ? t('flows.fullDetailInUse', { flows: answer.problem.flows.map((flow) => flow.name).join(', ') })
            : (answer.problem.title ?? t('connections.wizard.refused')),
        );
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

  // Continue on App details: the form's own checks, then the server's.
  const confirmDetails = async () => {
    const local = shown === 'google' ? checkGoogle(values, mode) : checkMicrosoft365(values, mode);
    const redirectChoice = redirectChoiceOf(shown, values);
    if (Object.keys(local).length > 0 || redirectChoice === null) {
      setFormError(null);
      showErrors(local);
      return;
    }

    const secret = hasSecretField(shown, values) && values.secret !== '' ? values.secret : null;
    const expiresOn = shown === 'microsoft365' && secret !== null && values.secretExpiresOn !== '' ? values.secretExpiresOn : null;
    if (mode === 'add' && connection === null) {
      const answer = await createConnection({
        label: values.label.trim(),
        provider: shown,
        providerSettings: settingsOf(shown, values, redirectChoice),
        secret,
        secretExpiresOn: shown === 'microsoft365' && values.shape === 'web' && values.secretExpiresOn !== '' ? values.secretExpiresOn : null,
      });
      if (!mounted.current) {
        return;
      }

      if (answer.kind === 'ok') {
        createdSecret.current = secret;
        setConnection(answer.value);
        await beginSignIn(answer.value, { redirectChoice });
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

    const newSecret = secret !== null && secret !== createdSecret.current ? secret : null;
    const request: AuthorizationRequest = { redirectChoice };
    if (start.kind === 'reauthorize' && start.calendarDetail !== undefined) {
      request.calendarDetail = start.calendarDetail;
    }

    if (settingsChanged(shown, connection.providerSettings, values)) {
      request.providerSettings = settingsOf(shown, values, redirectChoice);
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

  // The calendar step found the connection pending or set aside: the same dialog goes back to App details with the
  // stored values, as the row's "Sign in" or "Re-authorize" would.
  const reauthorize = async () => {
    if (connection === null) {
      return;
    }

    const answer = await getConnection(connection.id);
    if (!mounted.current) {
      return;
    }

    if (answer.kind !== 'ok') {
      handleCommon(answer, () => void run(() => later.current.reauthorize()));
      return;
    }

    setConnection(answer.value);
    setValues((current) => ({ ...valuesOf(answer.value), redirectChoice: current.redirectChoice ?? answer.value.providerSettings.redirectChoice }));
    setMode('reauthorize');
    setSignIn({ kind: 'none' });
    lastRequest.current = null;
    createdSecret.current = null;
    setErrors({});
    setFormError(null);
    setStep(2);
    focusFirstInBody();
  };

  const calendar = useCalendarChoice({
    connection,
    active: shown === 'google' && step === 4,
    inWizard: true,
    handleCommon,
    onReauthorize: () => void run(reauthorize),
  });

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
    later.current = { retrySetup, beginSignIn, confirmDetails, submitPaste, reauthorize };
  });

  const retryBlocked = () => {
    if (blocked === null) {
      return;
    }

    const { retry } = blocked;
    setBlocked(null);
    retry();
  };

  // A provider is chosen before anything is created; its own values start empty, with its preselection when its
  // facts are known (otherwise when they arrive).
  const chooseProvider = (next: Provider) => {
    if (next === provider || connection !== null) {
      return;
    }

    setProvider(next);
    const facts = next === 'google' ? googleSetup : microsoftSetup;
    setValues((current) => {
      const fresh = { ...emptyValues, label: current.label };
      return facts.kind === 'ok' ? preselect(next, fresh, facts.value) : fresh;
    });
    setErrors({});
    setFormError(null);
  };

  // Landing from the redirect, a connection that never completed a sign-in is being added; a completed sign-in no
  // longer says which it was, so the dialog is named after the connection.
  const title =
    mode === 'add' || (mode === 'outcome' && connection?.state === 'pending')
      ? t('connections.wizard.title.add')
      : mode === 'reauthorize' || (mode === 'outcome' && connection !== null && step !== 4)
        ? t('connections.wizard.title.reauthorize')
        : (connection?.label ?? t('connections.wizard.title.result'));
  const permissions =
    shown === 'google'
      ? googleSetup.kind === 'ok'
        ? (googleSetup.value.calendarAccesses.find((access) => access.name === values.calendarAccess)?.permissions.map((permission) => permission.name) ?? [])
        : []
      : microsoftSetup.kind === 'ok'
        ? microsoftSetup.value.permissions.map((permission) => permission.name)
        : [];
  const firstStep = mode === 'add' ? 1 : 2;
  const stepKeys = steps[shown];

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
    content = <ProviderStep provider={shown} locked={connection !== null} onChoose={chooseProvider} />;
  } else if (step === 2) {
    const onChange = (change: Partial<Values>) => {
      setValues((current) => ({ ...current, ...change }));
      setErrors((current) => clearFixed(current, { ...values, ...change }, shown));
    };
    content = (
      <form id={formId} onSubmit={submitDetails} noValidate>
        {start.kind === 'reauthorize' && start.calendarDetail === 'full' && shown === 'microsoft365' ? (
          <div className="banner info notice-block">
            <Icon name="info" />
            <div className="grow">{t('connections.wizard.calendarRead')}</div>
          </div>
        ) : null}
        {shown === 'google' ? (
          <GoogleDetails formId={formId} mode={mode} values={values} errors={errors} formError={formError} setup={googleSetup} onChange={onChange} onRetrySetup={() => retrySetup(shown)} busy={busy} />
        ) : (
          <Microsoft365Details
            formId={formId}
            mode={mode}
            values={values}
            errors={errors}
            formError={formError}
            setup={microsoftSetup}
            originalShape={originalShape}
            reason={reason}
            onChange={onChange}
            onBlurId={(field) => {
              const value = values[field];
              if (value.trim() !== '' && !isGuid(value)) {
                setErrors((current) => ({ ...current, [field]: t(field === 'tenantId' ? 'connections.wizard.tenant.invalid' : 'connections.wizard.client.invalid') }));
              }
            }}
            onRetrySetup={() => retrySetup(shown)}
            busy={busy}
          />
        )}
      </form>
    );
  } else if (step === 3) {
    content = (
      <SignInStep
        formId={formId}
        provider={shown}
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
  } else if (shown === 'google') {
    content = calendar.view;
  } else {
    content = <Microsoft365Done connection={connection} values={values} />;
  }

  const setupReady = setupOfProvider.kind === 'ok';
  const canContinue = blocked === null && loaded && !busy;
  return (
    <Dialog title={title} badge={t(shown === 'google' ? 'connections.provider.google.short' : 'connections.provider.microsoft365')} onClose={onClose} opener={opener}>
      {() => (
        <>
          <ol className="stepper">
            {stepKeys.map((key, index) => {
              const number = (index + 1) as Step;
              // The last step gets its check mark once it is reached and settled, also when the connection already has a
              // target (a re-authorization).
              const done = number < step || (number === 4 && step === 4 && calendar.chosen !== null);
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
            <span className="xsmall muted">{t('connections.wizard.stepOf', { step, count: stepKeys.length })}</span>
            {/* Each step's button is an element of its own (key): one element would become the next step's submit button
                while its click is handled, and the browser would then send the next step's empty form. The focus the
                first step's button held goes to the next step, since that button goes with its step. */}
            {step === 1 ? (
              <button
                key="choose"
                type="button"
                className="btn primary"
                onClick={() => {
                  setStep(2);
                  focusFirstInBody();
                }}
                disabled={!canContinue}
              >
                {t('connections.wizard.continue')}
                <Icon name="arrow-right" size="sm" />
              </button>
            ) : step === 2 ? (
              <button key="details" type="submit" form={formId} className="btn primary" disabled={!canContinue || !setupReady}>
                {busy ? <span className="spin" aria-hidden="true" /> : null}
                {t('connections.wizard.continue')}
                <Icon name="arrow-right" size="sm" />
              </button>
            ) : step === 3 ? (
              <button type="button" className="btn primary" disabled>
                {t('connections.wizard.continue')}
                <Icon name="arrow-right" size="sm" />
              </button>
            ) : shown === 'google' && calendar.chosen === null ? (
              <>
                <button type="button" className="btn" onClick={onClose} disabled={calendar.busy}>
                  {t('connections.calendar.skip')}
                </button>
                {calendar.hasList ? <UseButton choice={calendar} disabled={blocked !== null || busy} /> : null}
              </>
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

// The choice a provider's facts preselect when none is made: Google's first accepted redirect, which also replaces a
// redirect the facts no longer allow, and Microsoft 365's preselected shape, which leaves a chosen or stored one as it is.
function preselect(provider: Provider, values: Values, setup: GoogleSetup | Microsoft365Setup): Values {
  if (provider === 'google') {
    const facts = setup as GoogleSetup;
    const allowed = facts.redirects.some((redirect) => redirect.name === values.redirectChoice && redirect.allowed);
    return allowed ? values : { ...values, redirectChoice: firstAllowedRedirect(facts) };
  }

  const facts = setup as Microsoft365Setup;
  return values.shape === null ? { ...values, shape: preselectedShape(facts) } : values;
}

// Mobile and desktop where it returns here by itself, which the server says only while CretFlow runs at
// http://localhost: it needs no secret, and Web stays one click away (S-053). Otherwise the first allowed shape, Web
// wherever Microsoft accepts its redirect.
function preselectedShape(facts: Microsoft365Setup): RegistrationShape | null {
  const returnsByItself = facts.shapes.find((shape) => shape.name === 'public' && shape.allowed && shape.completion === 'automatic');
  return (returnsByItself ?? facts.shapes.find((shape) => shape.allowed))?.name ?? null;
}

// A field's message goes once the value is right; the server's message on another field stays.
function clearFixed(errors: Errors, values: Values, provider: Provider): Errors {
  const next = { ...errors };
  if (next.label !== undefined && values.label.trim() !== '') {
    delete next.label;
  }

  if (next.tenantId !== undefined && isGuid(values.tenantId)) {
    delete next.tenantId;
  }

  if (next.clientId !== undefined && (provider === 'google' ? values.clientId.trim() !== '' : isGuid(values.clientId))) {
    delete next.clientId;
  }

  if (next.shape !== undefined && values.shape !== null) {
    delete next.shape;
  }

  if (next.secret !== undefined && values.secret !== '') {
    delete next.secret;
  }

  if (next.calendarAccess !== undefined && values.calendarAccess !== null) {
    delete next.calendarAccess;
  }

  return next;
}

function ProviderStep({ provider, locked, onChoose }: { provider: Provider; locked: boolean; onChoose: (provider: Provider) => void }) {
  const name = useId();
  const cards: { value: Provider; icon: 'ms' | 'google'; title: MessageKey; body: MessageKey; where: MessageKey }[] = [
    { value: 'microsoft365', icon: 'ms', title: 'connections.provider.microsoft365', body: 'connections.wizard.provider.microsoft365', where: 'connections.wizard.provider.microsoft365.where' },
    { value: 'google', icon: 'google', title: 'connections.provider.google.short', body: 'connections.wizard.provider.google', where: 'connections.wizard.provider.google.where' },
  ];
  return (
    <>
      <p className="small muted step-intro">{t('connections.wizard.provider.intro')}</p>
      <fieldset className="radio-group">
        <legend className="sr-only">{t('connections.wizard.provider.label')}</legend>
        <div className="provider-pick">
          {cards.map((card) => (
            <label key={card.value} className={locked && card.value !== provider ? 'disabled' : undefined}>
              <input type="radio" name={name} value={card.value} checked={provider === card.value} disabled={locked && card.value !== provider} onChange={() => onChoose(card.value)} />
              <span className="prov lg">
                <Icon name={card.icon} />
              </span>
              <span>
                <b>{t(card.title)}</b>
                <small>{t(card.body)}</small>
                <small className="provider-where">{t(card.where)}</small>
              </span>
            </label>
          ))}
        </div>
      </fieldset>
    </>
  );
}
