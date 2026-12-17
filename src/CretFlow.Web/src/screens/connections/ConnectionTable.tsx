import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import type { Connection } from '../../api/connections';
import { Icon } from '../../app/Icon';
import { t } from '../../messages/messages';
import { daysUntil, formatDate, formatMoment, formatMomentDate } from '../../messages/format';
import { calendarPermission, googleReasonNames, providerNames, reasonNames } from './values';

export type RowAction = 'reauthorize' | 'secret' | 'calendar' | 'rename' | 'remove';

type TableProps = {
  connections: Connection[];
  focusId: string | null;
  onFocused: () => void;
  onAction: (action: RowAction, connection: Connection, opener: HTMLElement | null) => void;
};

export function ConnectionTable({ connections, focusId, onFocused, onAction }: TableProps) {
  const rows = useRef(new Map<string, HTMLTableRowElement>());

  // A link to /connections/{id} puts that row in view and focuses it, its action one Tab away.
  useEffect(() => {
    if (focusId === null) {
      return;
    }

    const row = rows.current.get(focusId.toLowerCase());
    if (row !== undefined) {
      row.scrollIntoView({ block: 'nearest' });
      row.focus();
    }

    onFocused();
  }, [focusId, onFocused]);

  return (
    <div className="card">
      <table className="table compact connections-table">
        <colgroup>
          <col className="col-connection" />
          <col className="col-account" />
          <col className="col-state" />
          <col />
          <col className="col-actions" />
        </colgroup>
        <thead>
          <tr>
            <th scope="col">{t('connections.column.connection')}</th>
            <th scope="col">{t('connections.column.account')}</th>
            <th scope="col">{t('connections.column.state')}</th>
            <th scope="col">{t('connections.column.usedBy')}</th>
            <th scope="col">
              <span className="sr-only">{t('connections.column.actions')}</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {connections.map((connection) => (
            <tr
              key={connection.id}
              data-connection-id={connection.id}
              tabIndex={-1}
              ref={(element) => {
                if (element === null) {
                  rows.current.delete(connection.id.toLowerCase());
                } else {
                  rows.current.set(connection.id.toLowerCase(), element);
                }
              }}
            >
              <td>
                <ConnectionCell connection={connection} />
              </td>
              <td>
                <AccountCell connection={connection} />
              </td>
              <td>
                <StateCell connection={connection} />
              </td>
              <td>
                <UsedByCell connection={connection} />
              </td>
              <td className="actions">
                <RowActions connection={connection} onAction={onAction} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function UsedByCell({ connection }: { connection: Connection }) {
  if (connection.usedBy.length === 0) {
    return <span className="muted used-by">{t('connections.usedBy.none')}</span>;
  }

  return <span className="used-by">{connection.usedBy.map((flow) => flow.name).join(', ')}</span>;
}

function ConnectionCell({ connection }: { connection: Connection }) {
  const provider = providerNames[connection.provider];
  const permission = calendarPermission(connection);
  const microsoft = connection.provider === 'microsoft365';
  const shape = connection.providerSettings.shape;
  const parts = [
    provider === undefined ? connection.provider : t(provider),
    permission,
    microsoft && shape !== null ? t(shape === 'web' ? 'connections.shape.web' : 'connections.shape.public') : null,
    microsoft ? null : connection.targetCalendarName !== null ? t('connections.target', { name: connection.targetCalendarName }) : connection.state === 'connected' ? t('connections.target.none') : null,
  ];
  // A long label or line is cut short with an ellipsis; its full text stays in the title. A Google row's line, which
  // ends with the target calendar's name, may take two lines before it is cut.
  return (
    <div className="row conn-cell">
      <span className="prov lg">
        <Icon name={microsoft ? 'ms' : 'google'} />
      </span>
      <span className="primary-cell">
        <span className="conn-label" title={connection.label}>
          {connection.label}
        </span>
        <span className={microsoft ? 'sub conn-sub' : 'sub conn-sub wrap-two'} title={parts.filter((part) => part !== null).join(' · ')}>
          {parts.map((part, index) =>
            part === null ? null : (
              <span key={index}>
                {index === 0 ? null : ' · '}
                {part === permission ? <span className="mono">{part}</span> : part}
              </span>
            ),
          )}
        </span>
      </span>
    </div>
  );
}

function AccountCell({ connection }: { connection: Connection }) {
  return (
    <>
      {connection.accountName === null ? (
        <span className="muted">{t('connections.account.none')}</span>
      ) : (
        <span className="account-name" title={connection.accountName}>
          {connection.accountName}
        </span>
      )}
      <span className="sub nowrap">
        {connection.providerSettings.tenantId === null ? (
          t('connections.account.google')
        ) : (
          <span className="mono guid" title={t('connections.account.tenant')}>
            {connection.providerSettings.tenantId}
          </span>
        )}
      </span>
    </>
  );
}

// The badge says the state in words, so it does not rely on its colour.
function StateCell({ connection }: { connection: Connection }) {
  const secretLine = connection.secretExpiry === 'unknown' ? t('connections.state.expiryUnknown') : null;
  const refreshed =
    connection.lastRefreshAt !== null
      ? t('connections.state.refreshed', { time: formatMoment(connection.lastRefreshAt) })
      : connection.consentedAt !== null
        ? t('connections.state.signedIn', { time: formatMoment(connection.consentedAt) })
        : null;

  if (connection.state === 'reauthorizationRequired') {
    const reason =
      connection.reason === null
        ? undefined
        : ((connection.provider === 'google' ? googleReasonNames[connection.reason] : undefined) ?? reasonNames[connection.reason]);
    return (
      <>
        <span className="badge danger">{t('connections.state.reauthorizationRequired')}</span>
        <span className="sub">
          {reason === undefined ? connection.reason : t(reason)}
          {connection.providerCode === null ? null : (
            <>
              {' · '}
              <span className="mono">{connection.providerCode}</span>
            </>
          )}
        </span>
      </>
    );
  }

  if (connection.state === 'pending') {
    return (
      <>
        <span className="badge neutral">{t('connections.state.pending')}</span>
        <span className="sub">{t('connections.state.pendingDetail')}</span>
      </>
    );
  }

  if (connection.warning === 'secretExpired') {
    return (
      <>
        <span className="badge danger">{t('connections.state.secretExpired')}</span>
        <span className="sub">{t('connections.state.expiredOn', { date: formatDate(connection.secretExpiresOn ?? '') })}</span>
      </>
    );
  }

  if (connection.warning === 'secretExpiresSoon' && connection.secretExpiresOn !== null) {
    const days = daysUntil(connection.secretExpiresOn);
    return (
      <>
        <span className="state-line">
          <span className="badge warn">{t('connections.state.secretExpiresSoon')}</span>
          <span className="days-left">{t(days === 1 ? 'connections.state.dayLeft' : 'connections.state.daysLeft', { days })}</span>
        </span>
        {refreshed === null ? null : <span className="sub">{refreshed}</span>}
      </>
    );
  }

  // Google may limit how long the owner's grant lasts; the date is shown when it returned one.
  const grantLine = connection.grantExpiresAt === null ? null : t('connections.state.grantEnds', { date: formatMomentDate(connection.grantExpiresAt) });
  return (
    <>
      <span className="badge ok">{t('connections.state.connected')}</span>
      {refreshed === null && secretLine === null ? null : <span className="sub">{[refreshed, secretLine].filter((line) => line !== null).join(' · ')}</span>}
      {grantLine === null ? null : <span className="sub">{grantLine}</span>}
    </>
  );
}

function RowActions({ connection, onAction }: { connection: Connection; onAction: TableProps['onAction'] }) {
  const microsoft = connection.provider === 'microsoft365';
  let primary: { action: RowAction; label: string; className: string; icon: 'refresh' | 'key' | 'calendar' } | null = null;
  if (connection.state === 'reauthorizationRequired') {
    primary = { action: 'reauthorize', label: t('connections.action.reauthorize'), className: 'btn sm primary', icon: 'refresh' };
  } else if (connection.state === 'pending') {
    primary = { action: 'reauthorize', label: t('connections.action.signIn'), className: 'btn sm', icon: 'refresh' };
  } else if (microsoft && connection.warning !== null) {
    primary = { action: 'secret', label: t('connections.action.secret'), className: 'btn sm', icon: 'key' };
  } else if (!microsoft && connection.state === 'connected' && connection.targetCalendarId === null) {
    // A skipped calendar step is one click away, under the menu's name.
    primary = { action: 'calendar', label: t('connections.action.calendar'), className: 'btn sm', icon: 'calendar' };
  }

  return (
    <div className="row-actions">
      {primary === null ? null : (
        <button type="button" className={primary.className} title={primary.label} onClick={(event) => onAction(primary.action, connection, event.currentTarget)}>
          <Icon name={primary.icon} size="xs" />
          <span className="btn-label">{primary.label}</span>
        </button>
      )}
      <RowMenu connection={connection} onAction={onAction} />
    </div>
  );
}

function RowMenu({ connection, onAction }: { connection: Connection; onAction: TableProps['onAction'] }) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  // A Google row offers what a Microsoft 365 row offers, under the same names, and its target calendar; a secret
  // belongs to a Microsoft 365 Web registration and to every Google OAuth client.
  const google = connection.provider === 'google';
  const hasSecret = google || connection.providerSettings.shape === 'web';
  const items: { action: RowAction; label: string; icon: 'refresh' | 'key' | 'calendar' | 'edit' | 'trash' }[] = [
    { action: 'reauthorize', label: t(connection.state === 'pending' ? 'connections.action.signIn' : 'connections.action.reauthorize'), icon: 'refresh' },
    ...(hasSecret ? [{ action: 'secret' as const, label: t('connections.action.secret'), icon: 'key' as const }] : []),
    ...(google ? [{ action: 'calendar' as const, label: t('connections.action.calendar'), icon: 'calendar' as const }] : []),
    { action: 'rename', label: t('connections.action.rename'), icon: 'edit' },
    { action: 'remove', label: t('connections.action.remove'), icon: 'trash' },
  ];

  useEffect(() => {
    if (!open) {
      return;
    }

    wrap.current?.querySelector<HTMLElement>('[role="menuitem"]')?.focus();
    const closeOutside = (event: MouseEvent) => {
      if (wrap.current !== null && !wrap.current.contains(event.target as Node)) {
        setOpen(false);
      }
    };
    document.addEventListener('mousedown', closeOutside);
    return () => document.removeEventListener('mousedown', closeOutside);
  }, [open]);

  const moveFocus = (event: KeyboardEvent<HTMLDivElement>) => {
    const menuItems = [...(wrap.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [])];
    const index = menuItems.indexOf(document.activeElement as HTMLElement);
    if (event.key === 'Escape') {
      event.stopPropagation();
      setOpen(false);
      button.current?.focus();
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const step = event.key === 'ArrowDown' ? 1 : -1;
      menuItems[(index + step + menuItems.length) % menuItems.length]?.focus();
    } else if (event.key === 'Home' || event.key === 'End') {
      event.preventDefault();
      menuItems[event.key === 'Home' ? 0 : menuItems.length - 1]?.focus();
    } else if (event.key === 'Tab') {
      setOpen(false);
    }
  };

  return (
    <div className="menu-wrap" ref={wrap}>
      <button
        ref={button}
        type="button"
        className="btn sm ghost icon"
        aria-label={t('connections.action.more', { label: connection.label })}
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
      >
        <Icon name="dots" size="sm" />
      </button>
      {open ? (
        <div className="menu row-menu" role="menu" aria-label={t('connections.action.more', { label: connection.label })} onKeyDown={moveFocus}>
          {items.map((item) => (
            <button
              key={item.action}
              type="button"
              role="menuitem"
              tabIndex={-1}
              className={item.action === 'remove' ? 'danger' : undefined}
              onClick={() => {
                setOpen(false);
                onAction(item.action, connection, button.current);
              }}
            >
              <Icon name={item.icon} size="sm" />
              {item.label}
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}
