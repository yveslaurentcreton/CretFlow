import { sendJson } from './http';

// Typed wrappers for the endpoints under /api/connections. Every call answers an ApiAnswer instead of throwing, so a
// screen shows a state for each answer of the server. A secret goes out in a request body only: never in an address,
// an error or a log.

export type ConnectionState = 'pending' | 'connected' | 'reauthorizationRequired';

export type RegistrationShape = 'web' | 'public';

export type Completion = 'automatic' | 'pasteBack';

export type ProviderSettings = {
  clientId: string;
  tenantId: string | null;
  shape: RegistrationShape | null;
  calendarAccess: string | null;
  redirectChoice: 'public' | 'localhost';
};

export type Connection = {
  id: string;
  provider: string;
  label: string;
  providerSettings: ProviderSettings;
  accountName: string | null;
  state: ConnectionState;
  reason: string | null;
  providerCode: string | null;
  secretSet: boolean;
  secretExpiresOn: string | null;
  warning: 'secretExpiresSoon' | 'secretExpired' | null;
  secretExpiry: 'unknown' | null;
  grantedScopes: string[];
  requiredScopes: string[];
  consentedAt: string | null;
  lastRefreshAt: string | null;
  grantExpiresAt: string | null;
  targetCalendarId: string | null;
  targetCalendarName: string | null;
};

export type Microsoft365Setup = {
  shapes: {
    name: RegistrationShape;
    platform: string;
    redirectUri: string;
    completion: Completion;
    allowed: boolean;
    notAllowedReason: string | null;
  }[];
  permissions: { name: string; meaning: string }[];
};

export type NewConnection = {
  label: string;
  provider: string;
  providerSettings: ProviderSettings;
  secret: string | null;
  secretExpiresOn: string | null;
};

export type AuthorizationRequest = {
  redirectChoice: 'public' | 'localhost';
  providerSettings?: ProviderSettings;
  secret?: string;
  secretExpiresOn?: string | null;
};

export type StartedAuthorization = {
  authorizationId: string;
  authorizationUrl: string;
  redirectUri: string;
  completion: Completion;
  expiresAt: string;
};

// Reason and the fields after it are set for a failed authorization only.
export type AuthorizationState = {
  authorizationId: string;
  connectionId: string;
  status: 'pending' | 'completed' | 'failed' | 'expired';
  expiresAt: string;
  reason: string | null;
  providerCode: string | null;
  providerError: string | null;
  description: string | null;
  explanation: string | null;
  action: string | null;
  guideSection: string | null;
  detail: string | null;
};

// A problem as the server sent it. Its texts are shown as they are.
export type Problem = {
  title: string | null;
  detail: string | null;
  reason: string | null;
  errors: Record<string, string[]>;
  existingConnectionId: string | null;
};

export type ApiAnswer<T> =
  | { kind: 'ok'; value: T }
  | { kind: 'invalid'; problem: Problem }
  | { kind: 'not-found' }
  | { kind: 'conflict'; problem: Problem }
  | { kind: 'inactive'; problem: Problem }
  | { kind: 'signed-out' }
  | { kind: 'failed' };

const base = '/api/connections';

export function listConnections(): Promise<ApiAnswer<Connection[]>> {
  return call(
    () => get(base),
    async (response) => ((await response.json()) as { connections: Connection[] }).connections,
  );
}

export function getConnection(id: string): Promise<ApiAnswer<Connection>> {
  return call(() => get(`${base}/${id}`), json<Connection>);
}

export function getMicrosoft365Setup(): Promise<ApiAnswer<Microsoft365Setup>> {
  return call(() => get(`${base}/setup/microsoft365`), json<Microsoft365Setup>);
}

export function createConnection(connection: NewConnection): Promise<ApiAnswer<Connection>> {
  return call(() => sendJson('POST', base, connection), json<Connection>);
}

export function renameConnection(id: string, label: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('PATCH', `${base}/${id}`, { label }), nothing);
}

export function replaceSecret(id: string, secret: string, secretExpiresOn: string | null): Promise<ApiAnswer<void>> {
  return call(() => sendJson('PUT', `${base}/${id}/secret`, { secret, secretExpiresOn }), nothing);
}

export function removeConnection(id: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('DELETE', `${base}/${id}`), nothing);
}

export function startAuthorization(id: string, request: AuthorizationRequest): Promise<ApiAnswer<StartedAuthorization>> {
  return call(() => sendJson('POST', `${base}/${id}/authorization`, request), json<StartedAuthorization>);
}

export function getAuthorization(id: string, authorizationId: string): Promise<ApiAnswer<AuthorizationState>> {
  return call(() => get(`${base}/${id}/authorization/${authorizationId}`), json<AuthorizationState>);
}

export function completePastedAuthorization(id: string, address: string): Promise<ApiAnswer<AuthorizationState>> {
  return call(() => sendJson('POST', `${base}/${id}/authorization/complete`, { address }), json<AuthorizationState>);
}

function get(url: string): Promise<Response> {
  return fetch(url, { headers: { Accept: 'application/json' } });
}

async function json<T>(response: Response): Promise<T> {
  return (await response.json()) as T;
}

async function nothing(): Promise<void> {}

async function call<T>(send: () => Promise<Response>, read: (response: Response) => Promise<T>): Promise<ApiAnswer<T>> {
  try {
    const response = await send();
    if (response.ok) {
      return { kind: 'ok', value: await read(response) };
    }

    switch (response.status) {
      case 400:
        return { kind: 'invalid', problem: await problemOf(response) };
      case 401:
        return { kind: 'signed-out' };
      case 404:
        return { kind: 'not-found' };
      case 409:
        return { kind: 'conflict', problem: await problemOf(response) };
      case 503: {
        const problem = await problemOf(response);
        return problem.reason === 'instanceNotActive' ? { kind: 'inactive', problem } : { kind: 'failed' };
      }
      default:
        return { kind: 'failed' };
    }
  } catch {
    return { kind: 'failed' };
  }
}

async function problemOf(response: Response): Promise<Problem> {
  let body: Record<string, unknown> = {};
  try {
    const parsed: unknown = await response.json();
    if (parsed !== null && typeof parsed === 'object') {
      body = parsed as Record<string, unknown>;
    }
  } catch {
    // A problem without a readable body has no texts to show.
  }

  return {
    title: text(body.title),
    detail: text(body.detail),
    reason: text(body.reason),
    errors: errorsOf(body.errors),
    existingConnectionId: text(body.existingConnectionId),
  };
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

function errorsOf(value: unknown): Record<string, string[]> {
  if (value === null || typeof value !== 'object') {
    return {};
  }

  const errors: Record<string, string[]> = {};
  for (const [field, messages] of Object.entries(value as Record<string, unknown>)) {
    if (Array.isArray(messages)) {
      errors[field] = messages.filter((message): message is string => typeof message === 'string');
    }
  }

  return errors;
}
