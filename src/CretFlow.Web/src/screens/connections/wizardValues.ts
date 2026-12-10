import type { CalendarAccess, Connection, ProviderSettings, RedirectChoice, RegistrationShape } from '../../api/connections';
import type { Provider } from './values';

// What the wizard's App details hold for either provider. A Microsoft 365 connection has a tenant and a shape; a
// Google connection has a calendar access and a redirect choice. The secret lives in this memory only.
export type Values = {
  label: string;
  tenantId: string;
  clientId: string;
  shape: RegistrationShape | null;
  secret: string;
  secretExpiresOn: string;
  calendarAccess: CalendarAccess | null;
  redirectChoice: RedirectChoice | null;
};

export type Field = 'label' | 'tenantId' | 'clientId' | 'shape' | 'secret' | 'secretExpiresOn' | 'calendarAccess' | 'redirectChoice' | 'address';

export type Errors = Partial<Record<Field, string>>;

export type Mode = 'add' | 'reauthorize' | 'outcome';

export type Load<T> = { kind: 'loading' } | { kind: 'ok'; value: T } | { kind: 'failed' };

export const fieldOrder: Field[] = ['label', 'tenantId', 'clientId', 'shape', 'secret', 'secretExpiresOn', 'calendarAccess', 'redirectChoice', 'address'];

// "create" is preselected for Google (open decision 4); the redirect follows the setup facts once they are read.
export const emptyValues: Values = {
  label: '',
  tenantId: '',
  clientId: '',
  shape: null,
  secret: '',
  secretExpiresOn: '',
  calendarAccess: 'created',
  redirectChoice: null,
};

export function valuesOf(connection: Connection): Values {
  return {
    label: connection.label,
    tenantId: connection.providerSettings.tenantId ?? '',
    clientId: connection.providerSettings.clientId,
    shape: connection.providerSettings.shape,
    secret: '',
    secretExpiresOn: connection.secretExpiresOn ?? '',
    calendarAccess: connection.providerSettings.calendarAccess,
    redirectChoice: connection.provider === 'google' ? connection.providerSettings.redirectChoice : null,
  };
}

// The server's field names, per provider: for Microsoft 365 the redirect follows the shape, for Google it is its own
// choice.
export function fieldOf(name: string, provider: Provider): Field | undefined {
  switch (name) {
    case 'label':
      return 'label';
    case 'providerSettings.tenantId':
      return 'tenantId';
    case 'providerSettings.clientId':
      return 'clientId';
    case 'providerSettings.shape':
      return 'shape';
    case 'providerSettings.calendarAccess':
      return 'calendarAccess';
    case 'providerSettings.redirectChoice':
    case 'redirectChoice':
      return provider === 'google' ? 'redirectChoice' : 'shape';
    case 'secret':
      return 'secret';
    case 'secretExpiresOn':
      return 'secretExpiresOn';
    case 'address':
      return 'address';
    default:
      return undefined;
  }
}

export function redirectChoiceOf(provider: Provider, values: Values): RedirectChoice | null {
  if (provider === 'google') {
    return values.redirectChoice;
  }

  return values.shape === null ? null : values.shape === 'web' ? 'public' : 'localhost';
}

export function settingsOf(provider: Provider, values: Values, redirectChoice: RedirectChoice): ProviderSettings {
  return provider === 'google'
    ? { clientId: values.clientId.trim(), tenantId: null, shape: null, calendarAccess: values.calendarAccess, redirectChoice }
    : { clientId: values.clientId.trim(), tenantId: values.tenantId.trim(), shape: values.shape, calendarAccess: null, redirectChoice };
}

function sameId(left: string | null, right: string): boolean {
  return (left ?? '').toLowerCase() === right.trim().toLowerCase();
}

// Whether the app details differ from the stored ones; the redirect choice travels with every authorization.
export function settingsChanged(provider: Provider, stored: ProviderSettings, values: Values): boolean {
  if (provider === 'google') {
    return stored.clientId !== values.clientId.trim() || stored.calendarAccess !== values.calendarAccess;
  }

  return !sameId(stored.tenantId, values.tenantId) || !sameId(stored.clientId, values.clientId) || stored.shape !== values.shape;
}

// Only a Microsoft 365 Web registration and a Google OAuth client have a secret; only the former an expiry date.
export function hasSecretField(provider: Provider, values: Values): boolean {
  return provider === 'google' || values.shape === 'web';
}
