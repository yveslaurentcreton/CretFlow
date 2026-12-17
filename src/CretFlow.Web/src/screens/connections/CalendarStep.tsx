import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { chooseTargetCalendar, createCalendar, listCalendars, type ApiAnswer, type Connection, type ConnectionCalendar, type Problem } from '../../api/connections';
import { Dialog } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { t } from '../../messages/messages';
import { FailedNotice, FieldError, InactiveNotice, Rich } from './parts';
import { calendarPermission } from './values';

// The target calendar of a Google connection (S-042, REQ-014): the last step of the wizard, and the "Choose calendar"
// dialog of the row menu. Owned access lists the calendars the account owns (the server leaves out shared ones);
// created access lists the calendars CretFlow created and creates a new one by name.
//
// What happened at Google decides what the owner may do next. An insert that Google may have carried out
// (calendarMayExist), or one it carried out that CretFlow could not store (calendarCreated, or a 409 without a state),
// is never sent again until the owner ticks that they looked in Google Calendar. Nothing is retried by itself, and a
// request that runs disables its button: the server does not guard against two inserts sent at the same moment.

const googleCalendarAddress = 'https://calendar.google.com/';

type Request = 'list' | 'create' | 'choose';

type Failure =
  | { kind: 'reauthorize'; text: string | null; signIn: boolean }
  | { kind: 'retry'; text: string | null; request: Request }
  | { kind: 'mayExist'; text: string | null }
  | { kind: 'created'; text: string | null };

// The answers every call shares (instanceNotActive, gone, signed out, no answer); true when handled by the caller.
export type CommonHandler = (answer: ApiAnswer<unknown>, retry: () => void) => boolean;

type Options = {
  connection: Connection | null;
  active: boolean;
  inWizard: boolean;
  handleCommon: CommonHandler;
  onReauthorize: () => void;
};

export type CalendarChoice = {
  view: ReactNode;
  // Whether there is a list to choose from; without one the footer has no "Use this calendar".
  hasList: boolean;
  canUse: boolean;
  busy: boolean;
  using: boolean;
  chosen: string | null;
  use: () => void;
};

export function useCalendarChoice({ connection, active, inWizard, handleCommon, onReauthorize }: Options): CalendarChoice {
  const [calendars, setCalendars] = useState<ConnectionCalendar[] | null>(null);
  const [selected, setSelected] = useState<string | null>(null);
  const [name, setName] = useState(t('connections.calendar.defaultName'));
  const [nameError, setNameError] = useState<string>();
  const [listError, setListError] = useState<string>();
  const [failure, setFailure] = useState<Failure | null>(null);
  const [looked, setLooked] = useState(false);
  const [creating, setCreating] = useState(false);
  const [running, setRunning] = useState<Request | null>(null);
  const [chosen, setChosen] = useState<string | null>(null);
  const flight = useRef(false);
  const mounted = useRef(true);
  const later = useRef<Record<Request, () => void>>({ list: () => {}, create: () => {}, choose: () => {} });
  const id = useId();

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const created = connection?.providerSettings.calendarAccess === 'created';
  // In the wizard, a connection that already has a target (a re-authorization) is done: another account is refused,
  // so the target stays valid, and no calendar is read. The row menu's "Choose calendar" changes it.
  const settled = inWizard && connection?.targetCalendarId != null ? (connection.targetCalendarName ?? null) : null;

  // One request at a time; a second click while one runs sends nothing.
  const send = useCallback(async <T,>(request: Request, call: () => Promise<ApiAnswer<T>>, onAnswer: (answer: ApiAnswer<T>) => void) => {
    if (flight.current) {
      return;
    }

    flight.current = true;
    setRunning(request);
    try {
      const answer = await call();
      if (mounted.current) {
        onAnswer(answer);
      }
    } finally {
      flight.current = false;
      if (mounted.current) {
        setRunning(null);
      }
    }
  }, []);

  // The answers of the calendar endpoints that are not shared with the other calls.
  const fail = useCallback(
    (request: Request, answer: ApiAnswer<unknown>): boolean => {
      const problem: Problem | undefined = answer.kind === 'conflict' ? answer.problem : answer.kind === 'failed' ? answer.problem : undefined;
      const text = problem?.title ?? problem?.detail ?? null;
      if (answer.kind === 'conflict' && problem?.state != null) {
        setFailure({ kind: 'reauthorize', text, signIn: problem.state === 'pending' });
        return true;
      }

      // An insert that reached the server and has no clear answer may have been carried out at Google: only a plain
      // 503 (nothing sent, or a rate limit) and a 502 (Google refused) are sure to have created nothing.
      if (request === 'create' && ((answer.kind === 'failed' && problem?.calendarCreated === true) || answer.kind === 'conflict')) {
        setLooked(false);
        setFailure({ kind: 'created', text });
        return true;
      }

      if (request === 'create' && answer.kind === 'failed' && (problem?.calendarMayExist === true || (answer.status !== 502 && answer.status !== 503))) {
        setLooked(false);
        setFailure({ kind: 'mayExist', text });
        return true;
      }

      if (answer.kind === 'conflict' || (answer.kind === 'failed' && (answer.status === 502 || answer.status === 503))) {
        setFailure({ kind: 'retry', text, request });
        return true;
      }

      // An answer none of the above knows ends in the failed notice with "Try again", never in a step left loading.
      const retry = () => later.current[request]();
      return handleCommon(answer, retry) || handleCommon({ kind: 'failed' }, retry);
    },
    [handleCommon],
  );

  const load = useCallback(() => {
    if (connection === null) {
      return;
    }

    void send('list', () => listCalendars(connection.id), (answer) => {
      if (answer.kind === 'ok') {
        setFailure(null);
        setCalendars(answer.value);
        // A selection the reloaded list no longer holds is dropped.
        setSelected((current) => (answer.value.some((calendar) => calendar.id === current) ? current : (answer.value.find((calendar) => calendar.target)?.id ?? null)));
        return;
      }

      fail('list', answer);
    });
  }, [connection, fail, send]);

  const create = () => {
    if (connection === null) {
      return;
    }

    const trimmed = name.trim();
    if (trimmed === '') {
      setNameError(t('connections.calendar.name.required'));
      document.getElementById(`${id}-name`)?.focus();
      return;
    }

    // The API creates the calendar and makes it the target in the same call (S-013): the step ends on Done.
    void send('create', () => createCalendar(connection.id, trimmed), (answer) => {
      if (answer.kind === 'ok') {
        setFailure(null);
        setLooked(false);
        setCreating(false);
        setNameError(undefined);
        setChosen(answer.value.name);
        return;
      }

      if (answer.kind === 'invalid') {
        setNameError(answer.problem.errors.name?.[0] ?? answer.problem.title ?? t('connections.wizard.refused'));
        return;
      }

      fail('create', answer);
    });
  };

  const use = () => {
    const calendar = calendars?.find((candidate) => candidate.id === selected);
    if (connection === null || calendar === undefined) {
      return;
    }

    void send('choose', () => chooseTargetCalendar(connection.id, calendar.id), (answer) => {
      if (answer.kind === 'ok') {
        setFailure(null);
        setChosen(calendar.name);
        return;
      }

      if (answer.kind === 'invalid') {
        setListError(answer.problem.errors.calendarId?.[0] ?? answer.problem.title ?? t('connections.wizard.refused'));
        return;
      }

      fail('choose', answer);
    });
  };

  useEffect(() => {
    later.current = { list: load, create, choose: use };
  });

  // The list is read each time the step opens (again after a re-authorization); otherwise only the owner's
  // "Try again" asks again.
  const opened = useRef(false);
  useEffect(() => {
    if (!active) {
      opened.current = false;
      return;
    }

    if (connection !== null && !opened.current) {
      opened.current = true;
      setFailure(null);
      if (settled === null) {
        load();
      }
    }
  }, [active, connection, settled, load]);

  const retry = (request: Request) => {
    setFailure(null);
    if (request === 'list' || request === 'choose' || calendars === null) {
      load();
    } else {
      later.current[request]();
    }
  };

  const busy = running !== null;
  const done = chosen ?? settled;
  const blocksCreate = (failure?.kind === 'mayExist' || failure?.kind === 'created') && !looked;
  const showCreate = created && failure?.kind !== 'reauthorize' && (creating || (calendars !== null && calendars.length === 0) || failure?.kind === 'mayExist' || failure?.kind === 'created');
  const label = connection?.label ?? '';

  let view: ReactNode;
  if (done !== null) {
    view = (
      <div className="signin-box ok" role="status">
        <span className="big-icon ok">
          <Icon name="check" />
        </span>
        <h3>{t('connections.calendar.done.title', { label })}</h3>
        <p className="small">
          {connection?.accountName == null ? null : `${t('connections.calendar.done.account', { account: connection.accountName })} `}
          {t('connections.calendar.done.target', { name: done })}
        </p>
      </div>
    );
  } else {
    const list = calendars ?? [];
    view = (
      <div className="calendar-step">
        <p className="small muted step-intro">
          {inWizard ? (
            <Rich
              text={t(created ? 'connections.calendar.intro.created' : 'connections.calendar.intro.owned')}
              parts={{ label: <b>{label}</b>, scope: <span className="mono">{connection === null ? '' : calendarPermission(connection)}</span> }}
            />
          ) : (
            t(created ? 'connections.calendar.menuIntro.created' : 'connections.calendar.menuIntro.owned')
          )}
        </p>
        {failure === null ? null : <FailureBanner failure={failure} busy={busy} looked={looked} onLooked={setLooked} onRetry={retry} onReauthorize={onReauthorize} />}
        {failure?.kind === 'reauthorize' ? null : calendars === null ? (
          failure === null ? (
            <p className="hint" role="status">
              {t('connections.calendar.loading')}
            </p>
          ) : null
        ) : list.length === 0 && !created ? (
          <p className="hint">{t('connections.calendar.none')}</p>
        ) : list.length === 0 ? null : (
          <fieldset className="field radio-group" aria-describedby={listError === undefined ? undefined : `${id}-list-error`}>
            <legend className="field-label">{t(created ? 'connections.calendar.legend.created' : 'connections.calendar.legend.owned')}</legend>
            <div className="choice calendar-list">
              {list.map((calendar) => (
                <label key={calendar.id}>
                  <input
                    type="radio"
                    name={`${id}-calendar`}
                    value={calendar.id}
                    checked={selected === calendar.id}
                    onChange={() => {
                      setSelected(calendar.id);
                      setListError(undefined);
                    }}
                  />
                  <b className="calendar-name">{calendar.name}</b>
                  <small>
                    {calendar.target
                        ? t('connections.calendar.current')
                        : calendar.primary
                          ? t('connections.calendar.primary')
                          : t(created ? 'connections.calendar.createdByCretFlow' : 'connections.calendar.owned')}
                  </small>
                </label>
              ))}
            </div>
            <FieldError id={`${id}-list-error`} message={listError} />
          </fieldset>
        )}
        {showCreate ? (
          <div className="field calendar-new">
            <label htmlFor={`${id}-name`}>{t('connections.calendar.name')}</label>
            <div className="row">
              <input
                id={`${id}-name`}
                className={nameError === undefined ? 'input' : 'input invalid'}
                value={name}
                onChange={(event) => {
                  setName(event.target.value);
                  setNameError(undefined);
                }}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') {
                    event.preventDefault();
                    if (!busy && !blocksCreate) {
                      create();
                    }
                  }
                }}
                aria-invalid={nameError === undefined ? undefined : true}
                aria-describedby={nameError === undefined ? `${id}-name-hint` : `${id}-name-error ${id}-name-hint`}
                autoComplete="off"
                maxLength={100}
              />
              <button type="button" className={list.length === 0 ? 'btn primary' : 'btn'} onClick={create} disabled={busy || blocksCreate}>
                {running === 'create' ? <span className="spin" aria-hidden="true" /> : <Icon name="plus" size="sm" />}
                {t('connections.calendar.create')}
              </button>
            </div>
            <FieldError id={`${id}-name-error`} message={nameError} />
            <span className="hint" id={`${id}-name-hint`}>
              {t(connection?.targetCalendarId == null ? 'connections.calendar.name.hint' : 'connections.calendar.name.hint.replace')}
            </span>
          </div>
        ) : created && calendars !== null && failure?.kind !== 'reauthorize' ? (
          <button type="button" className="btn sm ghost calendar-another" onClick={() => setCreating(true)} disabled={busy}>
            <Icon name="plus" size="xs" />
            {t('connections.calendar.another')}
          </button>
        ) : null}
        {inWizard ? <p className="hint calendar-later">{t(created ? 'connections.calendar.later' : 'connections.calendar.later.owned')}</p> : null}
      </div>
    );
  }

  const listed = calendars !== null && calendars.some((calendar) => calendar.id === selected);
  return {
    view,
    hasList: done === null && calendars !== null && calendars.length > 0 && failure?.kind !== 'reauthorize',
    canUse: done === null && listed && failure?.kind !== 'reauthorize' && !busy,
    busy,
    using: running === 'choose',
    chosen: done,
    use,
  };
}

function FailureBanner({
  failure,
  busy,
  looked,
  onLooked,
  onRetry,
  onReauthorize,
}: {
  failure: Failure;
  busy: boolean;
  looked: boolean;
  onLooked: (looked: boolean) => void;
  onRetry: (request: Request) => void;
  onReauthorize: () => void;
}) {
  const id = useId();
  const atGoogle = failure.kind === 'mayExist' || failure.kind === 'created';
  return (
    <div className={failure.kind === 'mayExist' ? 'banner warn calendar-failure' : 'banner danger calendar-failure'} role="alert">
      <Icon name="alert" />
      <div className="grow">
        <b>{failure.text ?? t('connections.calendar.failed')}</b>
        {atGoogle ? (
          <>
            <p>{t(failure.kind === 'mayExist' ? 'connections.calendar.mayExist' : 'connections.calendar.created.delete')}</p>
            <p>
              <a href={googleCalendarAddress} target="_blank" rel="noopener noreferrer" className="external-link">
                {t('connections.calendar.openGoogle')}
                <Icon name="external" size="xs" />
              </a>
            </p>
            <label className="check looked" htmlFor={`${id}-looked`}>
              <input id={`${id}-looked`} type="checkbox" checked={looked} onChange={(event) => onLooked(event.target.checked)} />
              <span>{t(failure.kind === 'mayExist' ? 'connections.calendar.looked' : 'connections.calendar.deleted')}</span>
            </label>
          </>
        ) : null}
      </div>
      {failure.kind === 'reauthorize' ? (
        <button type="button" className="btn sm primary" onClick={onReauthorize} disabled={busy}>
          <Icon name="refresh" size="xs" />
          {t(failure.signIn ? 'connections.action.signIn' : 'connections.action.reauthorize')}
        </button>
      ) : failure.kind === 'retry' ? (
        <button type="button" className="btn sm" onClick={() => onRetry(failure.request)} disabled={busy}>
          <Icon name="refresh" size="xs" />
          {t('connections.retry')}
        </button>
      ) : null}
    </div>
  );
}

type Blocked = { kind: 'inactive'; problem: Problem; retry: () => void } | { kind: 'failed'; retry: () => void };

// "Choose calendar" from the row menu: the same step in the same dialog, for a connection that skipped it or wants
// another target.
export function CalendarDialog({
  connection,
  opener,
  onClose,
  onDone,
  onGone,
  onSignedOut,
  onReauthorize,
}: {
  connection: Connection;
  opener: HTMLElement | null;
  onClose: () => void;
  onDone: () => void;
  onGone: () => void;
  onSignedOut: () => void;
  onReauthorize: (connection: Connection) => void;
}) {
  const [blocked, setBlocked] = useState<Blocked | null>(null);
  const handleCommon = useCallback<CommonHandler>(
    (answer, retry) => {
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
  const choice = useCalendarChoice({ connection, active: true, inWizard: false, handleCommon, onReauthorize: () => onReauthorize(connection) });
  const retryBlocked = () => {
    if (blocked !== null) {
      const { retry } = blocked;
      setBlocked(null);
      retry();
    }
  };

  return (
    <Dialog title={t('connections.calendar.title')} badge={connection.label} onClose={choice.chosen === null ? onClose : onDone} opener={opener}>
      {() => (
        <>
          <div className="body">
            {blocked === null ? null : blocked.kind === 'inactive' ? (
              <InactiveNotice problem={blocked.problem} onRetry={retryBlocked} busy={choice.busy} />
            ) : (
              <FailedNotice onRetry={retryBlocked} busy={choice.busy} />
            )}
            <div hidden={blocked !== null}>{choice.view}</div>
          </div>
          <footer>
            <span className="spacer" />
            {choice.chosen === null ? (
              <>
                <button type="button" className="btn ghost" onClick={onClose}>
                  {t('connections.cancel')}
                </button>
                {choice.hasList ? <UseButton choice={choice} disabled={blocked !== null} /> : null}
              </>
            ) : (
              <button type="button" className="btn primary" onClick={onDone}>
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

export function UseButton({ choice, disabled }: { choice: CalendarChoice; disabled: boolean }) {
  return (
    <button type="button" className="btn primary" onClick={choice.use} disabled={disabled || !choice.canUse}>
      {choice.using ? <span className="spin" aria-hidden="true" /> : <Icon name="check" size="sm" />}
      {t('connections.calendar.use')}
    </button>
  );
}
