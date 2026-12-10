import { useId, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { removeConnection, renameConnection, replaceSecret, type ApiAnswer, type Connection, type Problem } from '../../api/connections';
import { Dialog } from '../../app/Dialog';
import { Icon } from '../../app/Icon';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t } from '../../messages/messages';
import { FailedNotice, FieldError, InactiveNotice } from './parts';

export type DialogOutcome =
  | { kind: 'done' }
  | { kind: 'gone' }
  | { kind: 'conflict'; problem: Problem }
  | { kind: 'signed-out' };

type SmallDialogProps = {
  connection: Connection;
  opener: HTMLElement | null;
  onClose: () => void;
  onOutcome: (outcome: DialogOutcome) => void;
};

type Blocked = { kind: 'inactive'; problem: Problem } | { kind: 'failed' };

// One request at a time, the shared answers, and the notice that replaces the form while the server cannot act; the
// entered values stay in the form's state underneath.
function useRequest(onOutcome: (outcome: DialogOutcome) => void) {
  const [busy, setBusy] = useState(false);
  const [blocked, setBlocked] = useState<Blocked | null>(null);
  const running = useRef(false);

  const send = async <T,>(request: () => Promise<ApiAnswer<T>>, handle: (answer: ApiAnswer<T>) => boolean) => {
    if (running.current) {
      return;
    }

    running.current = true;
    setBusy(true);
    try {
      const answer = await request();
      if (handle(answer)) {
        setBlocked(null);
        return;
      }

      switch (answer.kind) {
        case 'ok':
          setBlocked(null);
          onOutcome({ kind: 'done' });
          break;
        case 'not-found':
          onOutcome({ kind: 'gone' });
          break;
        case 'conflict':
          onOutcome({ kind: 'conflict', problem: answer.problem });
          break;
        case 'signed-out':
          onOutcome({ kind: 'signed-out' });
          break;
        case 'inactive':
          setBlocked({ kind: 'inactive', problem: answer.problem });
          break;
        default:
          setBlocked({ kind: 'failed' });
      }
    } finally {
      running.current = false;
      setBusy(false);
    }
  };

  return { busy, blocked, send };
}

function DialogBody({ blocked, busy, onRetry, children }: { blocked: Blocked | null; busy: boolean; onRetry: () => void; children: ReactNode }) {
  return (
    <div className="body">
      {blocked === null ? null : blocked.kind === 'inactive' ? (
        <InactiveNotice problem={blocked.problem} onRetry={onRetry} busy={busy} />
      ) : (
        <FailedNotice onRetry={onRetry} busy={busy} />
      )}
      <div hidden={blocked !== null}>{children}</div>
    </div>
  );
}

// Replaces the client secret without signing in again (REQ-012). The field is never filled from anything stored and
// its value lives only while the dialog is open.
export function SecretDialog({ connection, opener, onClose, onOutcome }: SmallDialogProps) {
  const [secret, setSecret] = useState('');
  const [expiresOn, setExpiresOn] = useState('');
  const [errors, setErrors] = useState<{ secret?: string; secretExpiresOn?: string; form?: string }>({});
  const { busy, blocked, send } = useRequest(onOutcome);
  const focusAfterRender = useFocusAfterRender();
  const id = useId();
  // Only a Microsoft 365 Web registration has an expiry date; a Google OAuth client's secret does not expire.
  const google = connection.provider === 'google';

  const save = () =>
    send(
      () => replaceSecret(connection.id, secret, google || expiresOn === '' ? null : expiresOn),
      (answer) => {
        if (answer.kind !== 'invalid') {
          return false;
        }

        const problem = answer.problem;
        const known = { secret: problem.errors.secret?.[0], secretExpiresOn: problem.errors.secretExpiresOn?.[0] };
        setErrors({ ...known, form: known.secret === undefined && known.secretExpiresOn === undefined ? (problem.title ?? t('connections.wizard.refused')) : undefined });
        focusAfterRender(() => document.getElementById(known.secretExpiresOn !== undefined && known.secret === undefined ? `${id}-expires` : `${id}-secret`));
        return true;
      },
    );

  const submit = (event: FormEvent) => {
    event.preventDefault();
    void save();
  };

  return (
    <Dialog title={t('connections.secret.title')} badge={connection.label} size="narrow" onClose={onClose} opener={opener}>
      {() => (
        <form onSubmit={submit} noValidate>
          <DialogBody blocked={blocked} busy={busy} onRetry={() => void save()}>
            <p className="small muted step-intro">{t(google ? 'connections.secret.intro.google' : 'connections.secret.intro')}</p>
            <div className="field">
              <label htmlFor={`${id}-secret`}>{t('connections.secret.secret')}</label>
              <input
                id={`${id}-secret`}
                className={errors.secret === undefined ? 'input mono' : 'input mono invalid'}
                type="password"
                value={secret}
                onChange={(event) => {
                  setSecret(event.target.value);
                  setErrors((current) => ({ ...current, secret: undefined, form: undefined }));
                }}
                aria-invalid={errors.secret === undefined ? undefined : true}
                aria-describedby={errors.secret === undefined ? undefined : `${id}-secret-error`}
                autoComplete="new-password"
                spellCheck={false}
                data-autofocus
              />
              <FieldError id={`${id}-secret-error`} message={errors.secret} />
            </div>
            {google ? null : (
              <div className="field">
                <label htmlFor={`${id}-expires`}>{t('connections.wizard.expiresOn')}</label>
                <input
                  id={`${id}-expires`}
                  className={errors.secretExpiresOn === undefined ? 'input' : 'input invalid'}
                  type="date"
                  value={expiresOn}
                  onChange={(event) => setExpiresOn(event.target.value)}
                  aria-invalid={errors.secretExpiresOn === undefined ? undefined : true}
                  aria-describedby={errors.secretExpiresOn === undefined ? `${id}-expires-hint` : `${id}-expires-error ${id}-expires-hint`}
                />
                <FieldError id={`${id}-expires-error`} message={errors.secretExpiresOn} />
                <span className="hint" id={`${id}-expires-hint`}>
                  {t('connections.secret.expiresOn.hint')}
                </span>
              </div>
            )}
            {errors.form === undefined ? null : (
              <p className="form-error" role="alert">
                {errors.form}
              </p>
            )}
          </DialogBody>
          <footer>
            <span className="spacer" />
            <button type="button" className="btn ghost" onClick={onClose}>
              {t('connections.cancel')}
            </button>
            <button type="submit" className="btn primary" disabled={busy || blocked !== null}>
              {busy ? <span className="spin" aria-hidden="true" /> : <Icon name="key" size="sm" />}
              {t('connections.secret.save')}
            </button>
          </footer>
        </form>
      )}
    </Dialog>
  );
}

export function RenameDialog({ connection, opener, onClose, onOutcome }: SmallDialogProps) {
  const [label, setLabel] = useState(connection.label);
  const [error, setError] = useState<string>();
  const { busy, blocked, send } = useRequest(onOutcome);
  const focusAfterRender = useFocusAfterRender();
  const id = useId();

  const save = () => {
    if (label.trim() === '') {
      setError(t('connections.wizard.label.required'));
      return Promise.resolve();
    }

    return send(
      () => renameConnection(connection.id, label.trim()),
      (answer) => {
        // A label that another connection has is the server's refusal at the field; a lost change goes to the list.
        const refused =
          answer.kind === 'invalid'
            ? (answer.problem.errors.label?.[0] ?? answer.problem.title)
            : answer.kind === 'conflict' && answer.problem.existingConnectionId !== null
              ? answer.problem.title
              : undefined;
        if (refused === undefined) {
          return false;
        }

        setError(refused ?? t('connections.wizard.refused'));
        focusAfterRender(() => document.getElementById(`${id}-label`));
        return true;
      },
    );
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    void save();
  };

  return (
    <Dialog title={t('connections.rename.title')} badge={connection.label} size="narrow" onClose={onClose} opener={opener}>
      {() => (
        <form onSubmit={submit} noValidate>
          <DialogBody blocked={blocked} busy={busy} onRetry={() => void save()}>
            <div className="field">
              <label htmlFor={`${id}-label`}>{t('connections.wizard.label')}</label>
              <input
                id={`${id}-label`}
                className={error === undefined ? 'input' : 'input invalid'}
                value={label}
                onChange={(event) => {
                  setLabel(event.target.value);
                  setError(undefined);
                }}
                aria-invalid={error === undefined ? undefined : true}
                aria-describedby={error === undefined ? `${id}-hint` : `${id}-error ${id}-hint`}
                autoComplete="off"
                maxLength={100}
                data-autofocus
              />
              <FieldError id={`${id}-error`} message={error} />
              <span className="hint" id={`${id}-hint`}>
                {t('connections.wizard.label.hint')}
              </span>
            </div>
          </DialogBody>
          <footer>
            <span className="spacer" />
            <button type="button" className="btn ghost" onClick={onClose}>
              {t('connections.cancel')}
            </button>
            <button type="submit" className="btn primary" disabled={busy || blocked !== null}>
              {busy ? <span className="spin" aria-hidden="true" /> : null}
              {t('connections.rename.save')}
            </button>
          </footer>
        </form>
      )}
    </Dialog>
  );
}

export function RemoveDialog({ connection, opener, onClose, onOutcome }: SmallDialogProps) {
  const { busy, blocked, send } = useRequest(onOutcome);
  const remove = () => send(() => removeConnection(connection.id), () => false);

  return (
    <Dialog title={t('connections.remove.title', { label: connection.label })} size="narrow" onClose={onClose} opener={opener}>
      {() => (
        <>
          <DialogBody blocked={blocked} busy={busy} onRetry={() => void remove()}>
            <p className="small">{t(connection.provider === 'google' ? 'connections.remove.body.google' : 'connections.remove.body', { label: connection.label })}</p>
          </DialogBody>
          <footer>
            <span className="spacer" />
            <button type="button" className="btn ghost" onClick={onClose} data-autofocus>
              {t('connections.cancel')}
            </button>
            <button type="button" className="btn danger" onClick={() => void remove()} disabled={busy || blocked !== null}>
              {busy ? <span className="spin" aria-hidden="true" /> : <Icon name="trash" size="sm" />}
              {t('connections.remove.confirm')}
            </button>
          </footer>
        </>
      )}
    </Dialog>
  );
}
