import { discardBody, sendJson } from './http';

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
  calendarAccess: CalendarAccess | null;
  redirectChoice: RedirectChoice;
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
  usedBy: ConnectionUser[];
};

// A flow that uses the connection; a connection in use cannot be removed.
export type ConnectionUser = {
  id: string;
  name: string;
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

export type CalendarAccess = 'created' | 'owned';

export type RedirectChoice = 'public' | 'localhost';

// What the Google OAuth client needs, for CretFlow's public URL: the application type, each redirect with whether
// Google accepts it and why not, and the scopes of each calendar access with what they allow.
export type GoogleSetup = {
  clientType: string;
  redirects: {
    name: RedirectChoice;
    redirectUri: string;
    completion: Completion;
    allowed: boolean;
    notAllowedReason: string | null;
  }[];
  calendarAccesses: {
    name: CalendarAccess;
    permissions: { scope: string; name: string; meaning: string }[];
  }[];
};

export type ConnectionCalendar = { id: string; name: string; primary: boolean; target: boolean };

export type CreatedCalendar = { id: string; name: string };

export type NewConnection = {
  label: string;
  provider: string;
  providerSettings: ProviderSettings;
  secret: string | null;
  secretExpiresOn: string | null;
};

// The calendar permission a Microsoft 365 re-authorization asks for: Full needs Calendars.Read (REQ-007).
export type CalendarDetail = 'basic' | 'full';

export type AuthorizationRequest = {
  redirectChoice: 'public' | 'localhost';
  calendarDetail?: CalendarDetail;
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

// A problem as the server sent it. Its texts are shown as they are. The calendar calls add what happened at Google:
// the connection's state, a calendar that may exist, or one Google created that CretFlow could not store.
export type Problem = {
  title: string | null;
  detail: string | null;
  reason: string | null;
  errors: Record<string, string[]>;
  existingConnectionId: string | null;
  state: string | null;
  calendarMayExist: boolean;
  calendarCreated: boolean;
  calendarId: string | null;
  // The flow answers (S-027, S-021): the flow and the connection a refusal names, the scopes a re-authorization needs,
  // the flows that read a connection at the detail level Full, and a definition's problems with their codes.
  flowId: string | null;
  flowName: string | null;
  connectionId: string | null;
  scopes: string[];
  flows: ConnectionUser[];
  problems: DefinitionProblem[];
};

// One issue of a flow's settings or definition; the field is its path in the request, such as "settings.daysAhead".
export type DefinitionProblem = { field: string; code: string; message: string; nodeId: string | null };

export type ApiAnswer<T> =
  | { kind: 'ok'; value: T }
  | { kind: 'invalid'; problem: Problem }
  | { kind: 'not-found' }
  | { kind: 'conflict'; problem: Problem }
  | { kind: 'inactive'; problem: Problem }
  | { kind: 'signed-out' }
  // No usable answer. A request that reached the server carries its status and problem (a 502, a 503 that is not
  // instanceNotActive, a 500), which a screen may explain; a request that did not, neither.
  | { kind: 'failed'; status?: number; problem?: Problem };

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

export function getGoogleSetup(): Promise<ApiAnswer<GoogleSetup>> {
  return call(() => get(`${base}/setup/google`), json<GoogleSetup>);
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

export function listCalendars(id: string): Promise<ApiAnswer<ConnectionCalendar[]>> {
  return call(
    () => get(`${base}/${id}/calendars`),
    async (response) => ((await response.json()) as { calendars: ConnectionCalendar[] }).calendars,
  );
}

export function createCalendar(id: string, name: string): Promise<ApiAnswer<CreatedCalendar>> {
  return call(() => sendJson('POST', `${base}/${id}/calendars`, { name }), json<CreatedCalendar>);
}

export function chooseTargetCalendar(id: string, calendarId: string): Promise<ApiAnswer<void>> {
  return call(() => sendJson('PUT', `${base}/${id}/target-calendar`, { calendarId }), nothing);
}

export function get(url: string): Promise<Response> {
  return fetch(url, { headers: { Accept: 'application/json' } });
}

export async function json<T>(response: Response): Promise<T> {
  return (await response.json()) as T;
}

// For an answer without a value: a body, if any, is used all the same.
export async function nothing(response: Response): Promise<void> {
  discardBody(response);
}

// Sends a request and turns every answer into an ApiAnswer; the flows wrappers use it too.
export async function call<T>(send: () => Promise<Response>, read: (response: Response) => Promise<T>): Promise<ApiAnswer<T>> {
  try {
    const response = await send();
    if (response.ok) {
      return { kind: 'ok', value: await read(response) };
    }

    switch (response.status) {
      case 400:
        return { kind: 'invalid', problem: await problemOf(response) };
      case 401:
        discardBody(response);
        return { kind: 'signed-out' };
      case 404:
        discardBody(response);
        return { kind: 'not-found' };
      case 409:
        return { kind: 'conflict', problem: await problemOf(response) };
      case 503: {
        const problem = await problemOf(response);
        return problem.reason === 'instanceNotActive' ? { kind: 'inactive', problem } : { kind: 'failed', status: 503, problem };
      }
      default:
        return { kind: 'failed', status: response.status, problem: await problemOf(response) };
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
    state: text(body.state),
    calendarMayExist: body.calendarMayExist === true,
    calendarCreated: body.calendarCreated === true,
    calendarId: text(body.calendarId),
    flowId: text(body.flowId),
    flowName: text(body.flowName),
    connectionId: text(body.connectionId),
    scopes: Array.isArray(body.scopes) ? body.scopes.filter((scope): scope is string => typeof scope === 'string') : [],
    flows: listOf(body.flows, (item) => (typeof item.id === 'string' && typeof item.name === 'string' ? { id: item.id, name: item.name } : null)),
    problems: listOf(body.problems, (item) =>
      typeof item.field === 'string' && typeof item.code === 'string'
        ? { field: item.field, code: item.code, message: typeof item.message === 'string' ? item.message : '', nodeId: typeof item.nodeId === 'string' ? item.nodeId : null }
        : null,
    ),
  };
}

function listOf<T>(value: unknown, read: (item: Record<string, unknown>) => T | null): T[] {
  if (!Array.isArray(value)) {
    return [];
  }

  return value.flatMap((item: unknown) => {
    const found = item !== null && typeof item === 'object' ? read(item as Record<string, unknown>) : null;
    return found === null ? [] : [found];
  });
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
