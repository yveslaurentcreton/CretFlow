import { forwardRef } from 'react';
import type { Connection } from '../../api/connections';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { t, type MessageKey } from '../../messages/messages';

// Where a re-authorization opens: the connections screen with the connection's re-authorization, asking for
// Calendars.Read when the refusal named it (the connections screen reads both from the address).
export function reauthorizeHref(connectionId: string, scopes: string[]): string {
  const full = scopes.some((scope) => scope.endsWith('Calendars.Read'));
  return `/connections/${connectionId}?reauthorize=1${full ? '&calendarDetail=full' : ''}`;
}

export function connectionLabel(connections: Connection[], id: string | null): string {
  return connections.find((connection) => connection.id === id)?.label ?? t('flows.route.unknown');
}

export type ReauthorizeVariant = 'save' | 'create' | 'enable';

const reauthorizeTexts: Record<ReauthorizeVariant, MessageKey> = {
  save: 'flows.reauthorize.save',
  create: 'flows.reauthorize.create',
  enable: 'flows.reauthorize.enable',
};

// A save, a creation or an enable that needs more permissions on a connection: what happens, and the way to it.
export const ReauthorizeNotice = forwardRef<HTMLDivElement, { label: string; connectionId: string; scopes: string[]; variant: ReauthorizeVariant }>(
  function ReauthorizeNotice({ label, connectionId, scopes, variant }, ref) {
    return (
      <div className="banner warn notice-block flow-notice" role="alert" tabIndex={-1} ref={ref}>
        <Icon name="key" />
        <div className="grow">
          <b>{t('flows.reauthorize.title', { connection: label })}</b>
          <p>{t(reauthorizeTexts[variant], { connection: label })}</p>
        </div>
        <Link className="btn sm primary" href={reauthorizeHref(connectionId, scopes)}>
          <Icon name="refresh" size="xs" />
          {t('flows.reauthorize.action')}
        </Link>
      </div>
    );
  },
);
