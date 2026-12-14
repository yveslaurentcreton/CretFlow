import { useCallback, useEffect, useRef, useState } from 'react';
import { announceAttentionChanged } from '../../api/attention';
import { listConnections, type CalendarDetail, type Connection, type Problem } from '../../api/connections';
import { getPublicUrl, type PublicUrl } from '../../api/settings';
import { Icon } from '../../app/Icon';
import { replace, usePathname } from '../../app/router';
import { formatDate } from '../../messages/format';
import { t } from '../../messages/messages';
import { EmptyState } from '../NothingYet';
import { CalendarDialog } from './CalendarStep';
import { ConnectionTable, type RowAction } from './ConnectionTable';
import { ConnectionWizard, type WizardStart } from './ConnectionWizard';
import { FailedNotice, InactiveNotice } from './parts';
import { RemoveDialog, RenameDialog, SecretDialog, type DialogOutcome } from './SmallDialogs';

type ListState = { kind: 'loading' } | { kind: 'loaded'; connections: Connection[] } | { kind: 'inactive'; problem: Problem } | { kind: 'failed' };

type Notice = { kind: 'invalid-sign-in' } | { kind: 'gone' } | { kind: 'conflict'; title: string | null };

type Open =
  | { kind: 'wizard'; start: WizardStart; opener: HTMLElement | null }
  | { kind: 'secret' | 'calendar' | 'rename' | 'remove'; connection: Connection; opener: HTMLElement | null }
  | null;

const connectionPath = /^\/connections\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/?$/i;
const guidValue = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// The connections screen (S-016): the list with its states and warnings, and the dialogs that change a connection.
export function Connections({ onSessionEnded }: { onSessionEnded: () => void }) {
  const pathname = usePathname();
  const [list, setList] = useState<ListState>({ kind: 'loading' });
  const [notice, setNotice] = useState<Notice | null>(null);
  const [open, setOpen] = useState<Open>(null);
  const [focusId, setFocusId] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [reauthorizeFor, setReauthorizeFor] = useState<{ id: string; calendarDetail: CalendarDetail | undefined; secret?: boolean } | null>(null);
  const publicUrl = usePublicUrl();
  const mounted = useRef(true);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const apply = useCallback(
    (answer: Awaited<ReturnType<typeof listConnections>>) => {
      if (!mounted.current) {
        return;
      }

      setLoading(false);
      switch (answer.kind) {
        case 'ok':
          setList({ kind: 'loaded', connections: answer.value });
          break;
        case 'inactive':
          setList({ kind: 'inactive', problem: answer.problem });
          break;
        case 'signed-out':
          onSessionEnded();
          break;
        default:
          setList({ kind: 'failed' });
      }
    },
    [onSessionEnded],
  );

  const load = useCallback(() => listConnections().then(apply), [apply]);

  // The address says what to show: a sign-in result, a refused sign-in, or a row to focus. The query is taken out of
  // the address once it is read, so a reload does not repeat it.
  useEffect(() => {
    const id = connectionPath.exec(pathname)?.[1] ?? null;
    const query = new URLSearchParams(window.location.search);
    const authorization = query.get('authorization');
    const reauthorize = query.get('reauthorize') === '1';
    const detail = query.get('calendarDetail');
    const secret = query.get('secret') === '1';
    if (window.location.search !== '') {
      replace(pathname);
    }

    void Promise.resolve().then(() => {
      if (!mounted.current) {
        return;
      }

      if (authorization === 'invalid' && id === null) {
        setOpen(null);
        setNotice({ kind: 'invalid-sign-in' });
      } else if (id !== null && authorization !== null && guidValue.test(authorization)) {
        setOpen({ kind: 'wizard', start: { kind: 'outcome', connectionId: id, authorizationId: authorization }, opener: null });
      } else if (id !== null && reauthorize) {
        // A flow sends the owner here to re-authorize a connection, with Calendars.Read for the detail level Full. The
        // visit only opens the dialog; the sign-in starts when the owner continues. Only "full" is taken from an address:
        // nothing in CretFlow links to a narrower permission, which the dialog would not announce.
        setReauthorizeFor({ id, calendarDetail: detail === 'full' ? 'full' : undefined });
      } else if (id !== null && secret) {
        // The attention list's "Update secret" opens the connection's secret dialog; nothing is sent until the owner saves.
        setReauthorizeFor({ id, calendarDetail: undefined, secret: true });
      } else if (id !== null) {
        setFocusId(id);
      }
    });
  }, [pathname]);

  useEffect(() => {
    void load();
  }, [load]);

  // The re-authorization the address asked for opens once the connection is in the list.
  useEffect(() => {
    if (reauthorizeFor === null || list.kind !== 'loaded') {
      return;
    }

    const connection = list.connections.find((candidate) => candidate.id.toLowerCase() === reauthorizeFor.id.toLowerCase());
    void Promise.resolve().then(() => {
      if (!mounted.current) {
        return;
      }

      setReauthorizeFor(null);
      if (connection === undefined) {
        setNotice({ kind: 'gone' });
      } else if (reauthorizeFor.secret === true) {
        // Only a Microsoft 365 registration has a client secret that CretFlow keeps; any other connection is shown.
        if (connection.provider === 'microsoft365') {
          setOpen({ kind: 'secret', connection, opener: null });
        } else {
          setFocusId(connection.id);
        }
      } else {
        const calendarDetail = connection.provider === 'microsoft365' ? reauthorizeFor.calendarDetail : undefined;
        setOpen({ kind: 'wizard', start: { kind: 'reauthorize', connection, calendarDetail }, opener: null });
      }
    });
  }, [reauthorizeFor, list]);

  const reload = () => {
    setLoading(true);
    void load();
  };

  const closeAndReload = useCallback(() => {
    setOpen(null);
    announceAttentionChanged();
    void load();
  }, [load]);

  const dialogOutcome = (outcome: DialogOutcome) => {
    switch (outcome.kind) {
      case 'done':
        setNotice(null);
        break;
      case 'gone':
        setNotice({ kind: 'gone' });
        break;
      case 'conflict':
        setNotice({ kind: 'conflict', title: outcome.problem.title });
        break;
      case 'signed-out':
        onSessionEnded();
        return;
    }

    closeAndReload();
  };

  const act = (action: RowAction, connection: Connection, opener: HTMLElement | null) => {
    setNotice(null);
    if (action === 'reauthorize') {
      setOpen({ kind: 'wizard', start: { kind: 'reauthorize', connection }, opener });
    } else {
      setOpen({ kind: action, connection, opener });
    }
  };

  const addConnection = (opener: HTMLElement) => {
    setNotice(null);
    setOpen({ kind: 'wizard', start: { kind: 'add' }, opener });
  };

  const connections = list.kind === 'loaded' ? list.connections : [];
  const warned = connections.filter((connection) => connection.warning !== null && connection.secretExpiresOn !== null);
  const clearFocus = useCallback(() => setFocusId(null), []);

  return (
    <div className="page connections">
      <div className="page-head">
        <div>
          <h1>{t('connections.title')}</h1>
          <p>{t('connections.intro')}</p>
        </div>
        <span className="spacer" />
        {list.kind === 'loaded' ? (
          <button type="button" className="btn primary" onClick={(event) => addConnection(event.currentTarget)}>
            <Icon name="plus" size="sm" />
            {t('connections.add')}
          </button>
        ) : null}
      </div>

      {list.kind === 'inactive' ? (
        <InactiveNotice problem={list.problem} onRetry={reload} busy={loading} />
      ) : list.kind === 'failed' ? (
        <FailedNotice onRetry={reload} busy={loading} />
      ) : list.kind === 'loading' ? (
        <p className="sr-only" role="status">
          {t('connections.loading')}
        </p>
      ) : (
        <>
          {notice === null ? null : <ScreenNotice notice={notice} />}
          {warned.map((connection) => (
            <SecretBanner key={connection.id} connection={connection} onUpdate={(opener) => act('secret', connection, opener)} />
          ))}
          {connections.length === 0 ? (
            <EmptyState title={t('connections.empty.title')} body={t('connections.empty.body')}>
              <button type="button" className="btn primary" onClick={(event) => addConnection(event.currentTarget)}>
                <Icon name="plus" size="sm" />
                {t('connections.add')}
              </button>
            </EmptyState>
          ) : (
            <ConnectionTable connections={connections} focusId={focusId} onFocused={clearFocus} onAction={act} />
          )}
          {publicUrl === undefined ? null : (
            <p className="hint connections-foot">
              {t('connections.foot.before')}
              <span className="mono">{publicUrl.publicUrl.replace(/\/$/, '')}</span>
              {t('connections.foot.middle')}
              <span className="mono">{publicUrl.redirectUri}</span>
              {t('connections.foot.after')}
            </p>
          )}
        </>
      )}

      {open === null ? null : open.kind === 'wizard' ? (
        <ConnectionWizard
          start={open.start}
          opener={open.opener}
          onClose={closeAndReload}
          onGone={() => {
            setNotice({ kind: 'gone' });
            closeAndReload();
          }}
          onInvalidSignIn={() => {
            setNotice({ kind: 'invalid-sign-in' });
            closeAndReload();
          }}
          onSignedOut={onSessionEnded}
          onShowConnection={(id) => {
            closeAndReload();
            setFocusId(id);
          }}
        />
      ) : open.kind === 'calendar' ? (
        <CalendarDialog
          connection={open.connection}
          opener={open.opener}
          onClose={() => setOpen(null)}
          onDone={closeAndReload}
          onGone={() => {
            setNotice({ kind: 'gone' });
            closeAndReload();
          }}
          onSignedOut={onSessionEnded}
          onReauthorize={(connection) => setOpen({ kind: 'wizard', start: { kind: 'reauthorize', connection }, opener: open.opener })}
        />
      ) : open.kind === 'secret' ? (
        <SecretDialog connection={open.connection} opener={open.opener} onClose={() => setOpen(null)} onOutcome={dialogOutcome} />
      ) : open.kind === 'rename' ? (
        <RenameDialog connection={open.connection} opener={open.opener} onClose={() => setOpen(null)} onOutcome={dialogOutcome} />
      ) : (
        <RemoveDialog connection={open.connection} opener={open.opener} onClose={() => setOpen(null)} onOutcome={dialogOutcome} />
      )}
    </div>
  );
}

function ScreenNotice({ notice }: { notice: Notice }) {
  const text = notice.kind === 'invalid-sign-in' ? t('connections.notice.invalidSignIn') : notice.kind === 'gone' ? t('connections.notice.gone') : (notice.title ?? t('connections.notice.conflict'));
  return (
    <div className={notice.kind === 'gone' ? 'banner info notice-block' : 'banner warn notice-block'} role="status">
      <Icon name={notice.kind === 'gone' ? 'info' : 'alert'} />
      <div className="grow">
        {text}
        {notice.kind === 'conflict' ? ` ${t('connections.notice.reloaded')}` : null}
      </div>
    </div>
  );
}

function SecretBanner({ connection, onUpdate }: { connection: Connection; onUpdate: (opener: HTMLElement) => void }) {
  const expired = connection.warning === 'secretExpired';
  const date = formatDate(connection.secretExpiresOn ?? '');
  return (
    <div className={expired ? 'banner danger notice-block' : 'banner warn notice-block'}>
      <Icon name="alert" />
      <div className="grow">
        <b>{t(expired ? 'connections.banner.expired' : 'connections.banner.expires', { label: connection.label, date })}</b>{' '}
        {t('connections.banner.body')}
      </div>
      <button type="button" className="btn sm" onClick={(event) => onUpdate(event.currentTarget)}>
        {t('connections.action.secret')}
      </button>
    </div>
  );
}

function usePublicUrl(): PublicUrl | undefined {
  const [publicUrl, setPublicUrl] = useState<PublicUrl>();

  useEffect(() => {
    let current = true;
    getPublicUrl().then(
      (answer) => current && setPublicUrl(answer),
      () => current && setPublicUrl(undefined),
    );
    return () => {
      current = false;
    };
  }, []);

  return publicUrl;
}
