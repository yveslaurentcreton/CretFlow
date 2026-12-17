import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthorizationState, Connection, ConnectionCalendar, GoogleSetup } from '../../api/connections';
import { Connections } from './Connections';

// The Google path of the wizard, the calendar step and the Google row (S-042), against a fake API: fetch is replaced
// and answers per "METHOD /path", as in Connections.test.tsx.

type Answer = { status: number; body?: unknown };
type Route = Answer | ((body: unknown) => Answer | Promise<Answer>);

const googleId = '00000000-0000-0000-0000-000000000021';
const authorizationId = '00000000-0000-0000-0000-000000000031';
const clientId = '000000000000-example.apps.googleusercontent.com';
const scope = (name: string) => `https://www.googleapis.com/auth/${name}`;
const created = [scope('calendar.app.created'), 'openid', 'email'];
const owned = [scope('calendar.events.owned'), scope('calendar.calendarlist.readonly'), 'openid', 'email'];

const inactive: Answer = {
  status: 503,
  body: { title: 'This CretFlow instance is not active.', detail: 'Another instance holds the lease.', reason: 'instanceNotActive' },
};

function permission(name: string) {
  const short = name.replace('https://www.googleapis.com/auth/', '');
  return { scope: name, name: short, meaning: `Meaning of ${short}.` };
}

function googleSetup(overrides: Partial<GoogleSetup> = {}): GoogleSetup {
  return {
    clientType: 'Web application',
    redirects: [
      { name: 'public', redirectUri: 'https://cretflow.example.com/oauth/callback', completion: 'automatic', allowed: true, notAllowedReason: null },
      { name: 'localhost', redirectUri: 'http://localhost/cretflow/oauth/callback', completion: 'pasteBack', allowed: true, notAllowedReason: null },
    ],
    calendarAccesses: [
      { name: 'created', permissions: created.map(permission) },
      { name: 'owned', permissions: owned.map(permission) },
    ],
    ...overrides,
  };
}

const microsoftSetup = {
  shapes: [
    { name: 'web', platform: 'Web', redirectUri: 'https://cretflow.example.com/oauth/callback', completion: 'automatic', allowed: true, notAllowedReason: null },
    { name: 'public', platform: 'Mobile and desktop applications', redirectUri: 'http://localhost', completion: 'pasteBack', allowed: true, notAllowedReason: null },
  ],
  permissions: [{ name: 'Calendars.ReadBasic', meaning: 'Read the calendar.' }],
};

const homeArpaRefusal = 'Google accepts a redirect URI only on a host under a public top-level domain, and cretflow.home.arpa is not one.';

function google(overrides: Partial<Connection> = {}): Connection {
  const access = overrides.providerSettings?.calendarAccess ?? 'created';
  const scopes = access === 'owned' ? owned : created;
  return {
    id: googleId,
    provider: 'google',
    label: 'Personal Google',
    providerSettings: { clientId, tenantId: null, shape: null, calendarAccess: 'created', redirectChoice: 'public' },
    accountName: 'alex.example@example.com',
    state: 'connected',
    reason: null,
    providerCode: null,
    secretSet: true,
    secretExpiresOn: null,
    warning: null,
    secretExpiry: null,
    grantedScopes: scopes,
    requiredScopes: scopes.filter((name) => name !== 'email'),
    consentedAt: '2026-12-01T09:00:00Z',
    lastRefreshAt: '2026-12-10T09:00:00Z',
    grantExpiresAt: null,
    targetCalendarId: null,
    targetCalendarName: null,
    usedBy: [],
    ...overrides,
  };
}

const ownedGoogle = google({ providerSettings: { clientId, tenantId: null, shape: null, calendarAccess: 'owned', redirectChoice: 'public' } });

const ownedCalendars: ConnectionCalendar[] = [
  { id: 'primary-calendar-1', name: 'alex.example@example.com', primary: true, target: false },
  { id: 'calendar-clients-1', name: 'Clients', primary: false, target: false },
  { id: 'calendar-contoso-1', name: 'Contoso', primary: false, target: false },
];

const started = {
  authorizationId,
  authorizationUrl: 'https://accounts.example.com/o/oauth2/v2/auth?state=sample-state-1',
  redirectUri: 'https://cretflow.example.com/oauth/callback',
  completion: 'automatic',
  expiresAt: '2026-12-10T10:10:00Z',
};

function outcome(overrides: Partial<AuthorizationState> = {}): AuthorizationState {
  return {
    authorizationId,
    connectionId: googleId,
    status: 'completed',
    expiresAt: '2026-12-10T10:10:00Z',
    reason: null,
    providerCode: null,
    providerError: null,
    description: null,
    explanation: null,
    action: null,
    guideSection: null,
    detail: null,
    ...overrides,
  };
}

let root: Root | undefined;
let container: HTMLElement | undefined;
let routes: Record<string, Route>;
let fetchMock: ReturnType<typeof vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>>;
let sessionEnded: ReturnType<typeof vi.fn<() => void>>;

function server(initial: Record<string, Route>) {
  routes = initial;
  fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const key = `${init?.method ?? 'GET'} ${String(input)}`;
    if (key === 'GET /api/settings/public-url') {
      return Response.json({ publicUrl: 'https://cretflow.example.com/', redirectUri: 'https://cretflow.example.com/oauth/callback' });
    }

    if (key === 'GET /api/settings/version') {
      return Response.json({ version: '1.2.3' });
    }

    const route = routes[key];
    const body: unknown = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
    const answer = typeof route === 'function' ? await route(body) : (route ?? { status: 404 });
    return new Response(answer.body === undefined ? null : JSON.stringify(answer.body), { status: answer.status });
  });
  vi.stubGlobal('fetch', fetchMock);
}

function calls(key: string): unknown[] {
  return fetchMock.mock.calls
    .filter(([input, init]) => `${(init as RequestInit | undefined)?.method ?? 'GET'} ${String(input)}` === key)
    .map(([, init]) => {
      const body = (init as RequestInit | undefined)?.body;
      return typeof body === 'string' ? JSON.parse(body) : undefined;
    });
}

const realTimeout = globalThis.setTimeout;

async function settle() {
  for (let round = 0; round < 6; round++) {
    await act(async () => {
      await new Promise((resolve) => realTimeout(resolve, 0));
    });
  }
}

async function renderAt(address: string): Promise<HTMLElement> {
  window.history.replaceState(null, '', address);
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
  sessionEnded = vi.fn<() => void>();
  await act(async () => root?.render(<Connections onSessionEnded={sessionEnded} />));
  await settle();
  return container;
}

function dialog(): HTMLElement {
  const found = document.querySelector<HTMLElement>('[role="dialog"]');
  if (found === null) {
    throw new Error('No dialog is open.');
  }

  return found;
}

function button(scope: ParentNode, text: string): HTMLButtonElement {
  const found = [...scope.querySelectorAll<HTMLButtonElement>('button, a.btn')].find((candidate) => candidate.textContent?.trim() === text);
  if (found === undefined) {
    throw new Error(`No button "${text}".`);
  }

  return found;
}

function field(scope: ParentNode, label: string): HTMLInputElement {
  const found = [...scope.querySelectorAll('label')].find((candidate) => candidate.textContent === label);
  const id = found?.getAttribute('for');
  const input = id === null || id === undefined ? null : document.getElementById(id);
  if (!(input instanceof HTMLInputElement)) {
    throw new Error(`No field "${label}".`);
  }

  return input;
}

function radio(scope: ParentNode, title: string): HTMLInputElement {
  const label = [...scope.querySelectorAll('label')].find((candidate) => candidate.querySelector('b')?.textContent === title);
  const input = label?.querySelector('input');
  if (!(input instanceof HTMLInputElement)) {
    throw new Error(`No choice "${title}".`);
  }

  return input;
}

function checkbox(scope: ParentNode, text: string): HTMLInputElement {
  const label = [...scope.querySelectorAll('label')].find((candidate) => candidate.textContent === text);
  const input = label?.querySelector('input');
  if (!(input instanceof HTMLInputElement)) {
    throw new Error(`No checkbox "${text}".`);
  }

  return input;
}

async function click(element: Element) {
  await act(async () => (element as HTMLElement).dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 })));
  await settle();
}

async function type(input: HTMLInputElement, value: string) {
  const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
  await act(async () => {
    setValue?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

async function key(target: Element, name: string, shift = false) {
  await act(async () => target.dispatchEvent(new KeyboardEvent('keydown', { key: name, shiftKey: shift, bubbles: true, cancelable: true })));
  await settle();
}

function rowOf(page: HTMLElement, label: string): HTMLTableRowElement {
  const row = [...page.querySelectorAll<HTMLTableRowElement>('tbody tr')].find((candidate) => candidate.textContent?.includes(label));
  if (row === undefined) {
    throw new Error(`No row for ${label}.`);
  }

  return row;
}

function errorOf(input: Element): string | undefined {
  const ids = input.getAttribute('aria-describedby')?.split(' ') ?? [];
  return ids.map((id) => document.getElementById(id)).find((element) => element?.getAttribute('role') === 'alert')?.textContent ?? undefined;
}

function scopesShown(): string[] {
  return [...dialog().querySelectorAll('.perms code')].map((code) => code.textContent ?? '');
}

function alertText(): string {
  return dialog().querySelector('.calendar-failure')?.textContent ?? '';
}

async function openGoogleDetails(page: HTMLElement) {
  await click(button(page, 'Add connection'));
  await click(radio(dialog(), 'Google'));
  await click(button(dialog(), 'Continue'));
}

// The landing after Google's redirect, at the calendar step of a connection.
function serveCalendarStep(connection: Connection, calendars: ConnectionCalendar[], extra: Record<string, Route> = {}) {
  server({
    'GET /api/connections': { status: 200, body: { connections: [connection] } },
    [`GET /api/connections/${googleId}`]: { status: 200, body: connection },
    'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
    [`GET /api/connections/${googleId}/authorization/${authorizationId}`]: { status: 200, body: outcome() },
    [`GET /api/connections/${googleId}/calendars`]: { status: 200, body: { calendars } },
    ...extra,
  });
}

const landing = `/connections/${googleId}?authorization=${authorizationId}`;
const createKey = `POST /api/connections/${googleId}/calendars`;
const targetKey = `PUT /api/connections/${googleId}/target-calendar`;

beforeEach(() => {
  vi.setSystemTime(new Date('2026-12-10T10:00:00Z'));
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
});

afterEach(() => {
  act(() => root?.unmount());
  container?.remove();
  root = undefined;
  document.body.innerHTML = '';
  vi.useRealTimers();
});

describe('Google app details', () => {
  beforeEach(() => {
    server({
      'GET /api/connections': { status: 200, body: { connections: [] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: { shapes: [], permissions: [] } },
      'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
      'POST /api/connections': (body) => ({ status: 201, body: google({ ...(body as Partial<Connection>), state: 'pending', accountName: null }) }),
      [`POST /api/connections/${googleId}/authorization`]: { status: 200, body: started },
    });
  });

  it('providerStep_GoogleCard_IsOfferedAndChosenWithTheKeyboard', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await click(button(page, 'Add connection'));
    const card = radio(dialog(), 'Google');
    const group = card.closest('fieldset');

    // Act
    card.focus();
    await click(card);
    await key(card, 'Enter');
    await click(button(dialog(), 'Continue'));

    // Assert
    expect(card.disabled).toBe(false);
    expect(group?.querySelector('legend')?.textContent).toBe('Provider');
    expect(dialog().textContent).toContain('Configure your Google OAuth client');
    expect(dialog().querySelector('header .badge')?.textContent).toBe('Google');
    expect([...dialog().querySelectorAll('.stepper li')].map((step) => step.textContent?.replace(/\(completed\)|\d/g, ''))).toEqual(['Provider', 'App details', 'Sign in', 'Calendar']);
  });

  // The first step's button goes with its step, so the focus it held goes to the first control of "App details".
  it('appDetails_GoogleReachedFromTheFirstStep_TheFocusGoesToItsFirstControl', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await click(button(page, 'Add connection'));
    await click(radio(dialog(), 'Google'));
    const leaving = button(dialog(), 'Continue');
    act(() => leaving.focus());

    // Act
    await click(leaving);

    // Assert
    expect(document.activeElement).toBe(field(dialog(), 'Connection name'));
  });

  it('appDetails_Google_ShowsTheBannerFirstPreselectsCreateAndListsTheScopesOfTheChosenAccess', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openGoogleDetails(page);
    const body = dialog().querySelector('.body') as HTMLElement;
    const banner = body.querySelector('.banner.warn') as HTMLElement;
    const firstField = body.querySelector('input') as HTMLInputElement;

    // Act
    const createdChecked = radio(dialog(), 'Let CretFlow create its own calendar').checked;
    const createdScopes = scopesShown();
    await click(radio(dialog(), 'Use a calendar I already own'));
    const ownedScopes = scopesShown();

    // Assert
    expect(banner.textContent).toContain('Consent screen first.');
    expect(banner.textContent).toContain('Personal');
    expect(banner.textContent).toContain('In production');
    expect(banner.compareDocumentPosition(firstField) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(createdChecked).toBe(true);
    expect(createdScopes).toEqual([scope('calendar.app.created')]);
    expect(ownedScopes).toEqual([scope('calendar.events.owned'), scope('calendar.calendarlist.readonly')]);
    expect(dialog().querySelector('.scopes-label')?.textContent).toContain('also openid and email');
    expect(dialog().textContent).toContain('Web application');
    expect(dialog().querySelector('.copy-field code')?.textContent).toBe('https://cretflow.example.com/oauth/callback');
    const access = radio(dialog(), 'Use a calendar I already own').closest('fieldset');
    expect(access?.querySelector('legend')?.textContent).toBe('Calendar access');
    expect(access?.textContent).toContain('calendar.events.owned and calendar.calendarlist.readonly');
  });

  it('appDetails_PublicUrlOnHomeArpa_ShowsWhyThePublicRedirectIsRefusedAndTheLocalhostUri', async () => {
    // Arrange
    routes['GET /api/connections/setup/google'] = {
      status: 200,
      body: googleSetup({
        redirects: [
          { name: 'public', redirectUri: 'https://cretflow.home.arpa/oauth/callback', completion: 'automatic', allowed: false, notAllowedReason: homeArpaRefusal },
          { name: 'localhost', redirectUri: 'http://localhost/cretflow/oauth/callback', completion: 'pasteBack', allowed: true, notAllowedReason: null },
        ],
      }),
    };
    const page = await renderAt('/connections');

    // Act
    await openGoogleDetails(page);

    // Assert: there is nothing to choose, so neither the redirect choice nor the disclosure is shown.
    expect(dialog().querySelector('.copy-field code')?.textContent).toBe('http://localhost/cretflow/oauth/callback');
    expect(dialog().querySelector('.redirect-refused')?.textContent).toContain(homeArpaRefusal);
    expect(dialog().querySelector('.redirect-refused a')?.getAttribute('href')).toContain('google-setup.md#redirect-uri');
    expect(dialog().querySelector('details.no-host')).toBeNull();
    expect(dialog().querySelectorAll('input[name$="-redirectChoice"]')).toHaveLength(0);
  });

  it('appDetails_PublicRedirectRefused_SendsTheLocalhostRedirect', async () => {
    // Arrange
    routes['GET /api/connections/setup/google'] = {
      status: 200,
      body: googleSetup({
        redirects: [
          { name: 'public', redirectUri: 'https://cretflow.home.arpa/oauth/callback', completion: 'automatic', allowed: false, notAllowedReason: homeArpaRefusal },
          { name: 'localhost', redirectUri: 'http://localhost/cretflow/oauth/callback', completion: 'pasteBack', allowed: true, notAllowedReason: null },
        ],
      }),
    };
    const page = await renderAt('/connections');
    await openGoogleDetails(page);
    await type(field(dialog(), 'Connection name'), 'Personal Google');
    await type(field(dialog(), 'Client ID'), clientId);
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');

    // Act
    await click(button(dialog(), 'Continue'));

    // Assert
    expect(calls(`POST /api/connections/${googleId}/authorization`)).toEqual([{ redirectChoice: 'localhost' }]);
  });

  it('appDetails_GoogleChosenWhileTheMicrosoftFactsAreRead_ShowsTheGoogleRedirect', async () => {
    // Arrange
    let answerMicrosoft: (value: Answer) => void = () => {};
    routes['GET /api/connections/setup/microsoft365'] = () => new Promise<Answer>((resolve) => (answerMicrosoft = resolve));
    const page = await renderAt('/connections');

    // Act
    await openGoogleDetails(page);
    const uri = dialog().querySelector('.copy-field code')?.textContent;
    const continueDisabled = button(dialog(), 'Continue').disabled;
    answerMicrosoft({ status: 200, body: microsoftSetup });
    await settle();

    // Assert
    expect(uri).toBe('https://cretflow.example.com/oauth/callback');
    expect(continueDisabled).toBe(false);
  });

  it('providerStep_SwitchedBackAndForth_KeepsEachProvidersPreselection', async () => {
    // Arrange
    routes['GET /api/connections/setup/microsoft365'] = { status: 200, body: microsoftSetup };
    const page = await renderAt('/connections');
    await click(button(page, 'Add connection'));
    const choose = async (title: string) => {
      await click(radio(dialog(), title));
      await click(button(dialog(), 'Continue'));
      const checked = dialog().querySelector<HTMLInputElement>('input[name$="-redirectChoice"]:checked, input[name$="-shape"]:checked')?.value ?? null;
      await click(button(dialog(), 'Back'));
      return checked;
    };

    // Act
    const seen = [await choose('Microsoft 365'), await choose('Google'), await choose('Microsoft 365'), await choose('Google')];

    // Assert
    expect(seen).toEqual(['web', 'public', 'web', 'public']);
  });

  it('appDetails_GoogleFactsNotRead_LeavesTheAccessHintsOut', async () => {
    // Arrange
    routes['GET /api/connections/setup/google'] = () => new Promise<Answer>(() => {});
    const page = await renderAt('/connections');

    // Act
    await openGoogleDetails(page);

    // Assert
    const access = radio(dialog(), 'Let CretFlow create its own calendar').closest('label');
    expect(access?.querySelector('small')).toBeNull();
    expect(access?.textContent).not.toContain('only, the narrowest permission');
  });

  it('appDetails_Google_CreatesTheConnectionWithTheChoicesAndOpensGoogle', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openGoogleDetails(page);
    await type(field(dialog(), 'Connection name'), 'Personal Google');
    await type(field(dialog(), 'Client ID'), clientId);
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');
    await click(radio(dialog(), 'Localhost'));

    // Act
    await click(button(dialog(), 'Continue'));

    // Assert
    expect(calls('POST /api/connections')).toEqual([
      { label: 'Personal Google', provider: 'google', providerSettings: { clientId, tenantId: null, shape: null, calendarAccess: 'created', redirectChoice: 'localhost' }, secret: 'synthetic-secret-1', secretExpiresOn: null },
    ]);
    expect(calls(`POST /api/connections/${googleId}/authorization`)).toEqual([{ redirectChoice: 'localhost' }]);
    expect(dialog().textContent).toContain('Sign in to Google');
    expect(button(dialog(), 'Sign in with Google').getAttribute('href')).toBe(started.authorizationUrl);
    expect(document.body.innerHTML).not.toContain('synthetic-secret-1');
  });

  it('appDetails_ServerRefusesTheClientId_ShowsItsMessageAtTheField', async () => {
    // Arrange
    routes['POST /api/connections'] = { status: 400, body: { errors: { 'providerSettings.clientId': ['The client id of a Google OAuth client ends in .apps.googleusercontent.com.'] } } };
    const page = await renderAt('/connections');
    await openGoogleDetails(page);
    await type(field(dialog(), 'Connection name'), 'Personal Google');
    await type(field(dialog(), 'Client ID'), '00000000-0000-0000-0000-000000000101');

    // Act
    await click(button(dialog(), 'Continue'));

    // Assert
    const client = field(dialog(), 'Client ID');
    expect(client.getAttribute('aria-invalid')).toBe('true');
    expect(errorOf(client)).toBe('The client id of a Google OAuth client ends in .apps.googleusercontent.com.');
  });
});

describe('Google sign-in', () => {
  it('landing_PermissionUnticked_NamesItAndOffersTryAgain', async () => {
    // Arrange
    const pending = google({ state: 'pending', accountName: null });
    server({
      'GET /api/connections': { status: 200, body: { connections: [pending] } },
      [`GET /api/connections/${googleId}`]: { status: 200, body: pending },
      'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
      [`GET /api/connections/${googleId}/authorization/${authorizationId}`]: {
        status: 200,
        body: outcome({ status: 'failed', reason: 'scopeMissing', detail: 'calendar.app.created', explanation: 'The sign-in did not grant every permission CretFlow needs. Missing: calendar.app.created.', action: 'Sign in again and grant every permission on the consent screen.' }),
      },
      [`POST /api/connections/${googleId}/authorization`]: { status: 200, body: started },
    });

    // Act
    await renderAt(landing);
    const shown = dialog().textContent;
    const chip = dialog().querySelector('.chip')?.textContent;
    await click(button(dialog(), 'Try again'));

    // Assert
    expect(chip).toBe('calendar.app.created');
    expect(shown).toContain('Permission not granted');
    expect(shown).toContain('Missing: calendar.app.created.');
    expect(shown).toContain('leave every box ticked');
    expect(calls(`POST /api/connections/${googleId}/authorization`)).toEqual([{ redirectChoice: 'public' }]);
  });

  it('landing_Microsoft365PermissionMissing_ShowsTheServersActionNotTheAdviceAboutBoxes', async () => {
    // Arrange
    const microsoft = google({
      provider: 'microsoft365',
      label: 'Contoso',
      state: 'pending',
      accountName: null,
      providerSettings: { clientId: '00000000-0000-0000-0000-000000000101', tenantId: '00000000-0000-0000-0000-000000000001', shape: 'web', calendarAccess: null, redirectChoice: 'public' },
    });
    server({
      'GET /api/connections': { status: 200, body: { connections: [microsoft] } },
      [`GET /api/connections/${googleId}`]: { status: 200, body: microsoft },
      'GET /api/connections/setup/microsoft365': { status: 200, body: microsoftSetup },
      [`GET /api/connections/${googleId}/authorization/${authorizationId}`]: {
        status: 200,
        body: outcome({ status: 'failed', reason: 'scopeMissing', detail: 'Calendars.ReadBasic', explanation: 'The sign-in did not grant Calendars.ReadBasic.', action: 'Ask an administrator of the tenant to grant consent.' }),
      },
    });

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).toContain('Ask an administrator of the tenant to grant consent.');
    expect(dialog().textContent).not.toContain('leave every box ticked');
  });

  it('landing_GoogleRefused_OffersCopyDetails', async () => {
    // Arrange
    const pending = google({ state: 'pending', accountName: null });
    server({
      'GET /api/connections': { status: 200, body: { connections: [pending] } },
      [`GET /api/connections/${googleId}`]: { status: 200, body: pending },
      'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
      [`GET /api/connections/${googleId}/authorization/${authorizationId}`]: {
        status: 200,
        body: outcome({ status: 'failed', reason: 'providerError', providerError: 'access_denied', explanation: 'The sign-in was cancelled.', action: 'Sign in again and allow access.', guideSection: 'troubleshooting' }),
      },
    });

    // Act
    await renderAt(landing);

    // Assert
    expect(button(dialog(), 'Copy details')).toBeDefined();
    expect(dialog().textContent).not.toContain('Copy for the administrator');
  });

  it('landing_GoogleRefused_LinksToTheGoogleGuideSection', async () => {
    // Arrange
    const pending = google({ state: 'pending', accountName: null });
    server({
      'GET /api/connections': { status: 200, body: { connections: [pending] } },
      [`GET /api/connections/${googleId}`]: { status: 200, body: pending },
      'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
      [`GET /api/connections/${googleId}/authorization/${authorizationId}`]: {
        status: 200,
        body: outcome({ status: 'failed', reason: 'providerError', providerError: 'org_internal', explanation: 'The OAuth client is limited to an organization.', action: 'Use user type Personal or External.', guideSection: 'consent-screen' }),
      },
    });

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).toContain('Google refused the sign-in');
    expect(dialog().querySelector<HTMLAnchorElement>('.guide-line a')?.href).toBe('https://github.com/yveslaurentcreton/CretFlow/blob/v1.2.3/docs/google-setup.md#consent-screen');
    expect(dialog().querySelector('details.ask-it')).toBeNull();
  });
});

describe('Calendar step', () => {
  it('owned_ListsWhatTheApiReturnsAndUsesTheChosenCalendar', async () => {
    // Arrange
    serveCalendarStep(ownedGoogle, ownedCalendars, { [targetKey]: { status: 204 } });
    await renderAt(landing);
    const listed = [...dialog().querySelectorAll('.calendar-list b')].map((name) => name.textContent);
    const useBefore = button(dialog(), 'Use this calendar').disabled;
    const legend = dialog().querySelector('.calendar-list')?.closest('fieldset')?.querySelector('legend')?.textContent;

    // Act
    await click(radio(dialog(), 'Clients'));
    await click(button(dialog(), 'Use this calendar'));

    // Assert
    expect(listed).toEqual(['alex.example@example.com', 'Clients', 'Contoso']);
    expect(legend).toBe('Calendars you own');
    expect(useBefore).toBe(true);
    expect(calls(targetKey)).toEqual([{ calendarId: 'calendar-clients-1' }]);
    expect(dialog().textContent).toContain('CretFlow writes mirrored events to the calendar Clients.');
    expect(button(dialog(), 'Done')).toBeDefined();
  });

  it('created_CreateContoso_CallsTheApiOnceAndEndsOnDoneWithoutAPut', async () => {
    // Arrange
    serveCalendarStep(google(), [], { [createKey]: (body) => ({ status: 201, body: { id: 'calendar-contoso-2', name: (body as { name: string }).name } }) });
    await renderAt(landing);
    const defaultName = field(dialog(), 'Name of the new calendar').value;

    // Act
    await type(field(dialog(), 'Name of the new calendar'), 'Contoso');
    await click(button(dialog(), 'Create'));

    // Assert
    expect(defaultName).toBe('CretFlow');
    expect(calls(createKey)).toEqual([{ name: 'Contoso' }]);
    expect(calls(targetKey)).toHaveLength(0);
    expect(dialog().textContent).toContain('CretFlow writes mirrored events to the calendar Contoso.');
    expect(button(dialog(), 'Done')).toBeDefined();
    expect(dialog().textContent).not.toContain('Skip for now');
  });

  it('created_NoCalendarsYet_HasNoUseButtonAndCreateIsThePrimaryAction', async () => {
    // Arrange
    serveCalendarStep(google(), []);

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).not.toContain('Use this calendar');
    expect(button(dialog(), 'Create').classList.contains('primary')).toBe(true);
    expect(dialog().querySelector('.calendar-new .hint')?.textContent).toContain('becomes the target');
  });

  it('reauthorized_ConnectionWithATarget_EndsOnDoneNamingItWithoutReadingTheCalendars', async () => {
    // Arrange
    serveCalendarStep({ ...ownedGoogle, targetCalendarId: 'calendar-clients-1', targetCalendarName: 'Clients' }, ownedCalendars);

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).toContain('CretFlow writes mirrored events to the calendar Clients.');
    expect(button(dialog(), 'Done')).toBeDefined();
    expect(calls(`GET /api/connections/${googleId}/calendars`)).toHaveLength(0);
  });

  it('list_AnsweredSomethingUnknown_EndsInTheFailedNoticeWithTryAgain', async () => {
    // Arrange
    serveCalendarStep(ownedGoogle, ownedCalendars, { [`GET /api/connections/${googleId}/calendars`]: { status: 400, body: { title: 'Unexpected.' } } });

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).not.toContain('Loading calendars');
    expect(button(dialog(), 'Try again')).toBeDefined();
  });

  it('created_EnterInTheNameField_CreatesWithTheKeyboard', async () => {
    // Arrange
    serveCalendarStep(google(), [], { [createKey]: (body) => ({ status: 201, body: { id: 'calendar-cretflow-2', name: (body as { name: string }).name } }) });
    await renderAt(landing);
    const name = field(dialog(), 'Name of the new calendar');

    // Act
    name.focus();
    await key(name, 'Enter');

    // Assert
    expect(calls(createKey)).toEqual([{ name: 'CretFlow' }]);
    expect(dialog().textContent).toContain('CretFlow writes mirrored events to the calendar CretFlow.');
  });

  it('skip_LeavesTheConnectionWithoutATargetAndTheRowOffersChooseCalendar', async () => {
    // Arrange
    serveCalendarStep(google(), []);
    const page = await renderAt(landing);

    // Act
    await click(button(dialog(), 'Skip for now'));
    await click(page.querySelector('[aria-label="More actions for Personal Google"]') as HTMLElement);

    // Assert
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(calls(createKey)).toHaveLength(0);
    expect(calls(targetKey)).toHaveLength(0);
    expect(rowOf(page, 'Personal Google').textContent).toContain('no target calendar yet');
    expect([...page.querySelectorAll('[role="menuitem"]')].map((item) => item.textContent)).toContain('Choose calendar');
  });

  it('create_AnsweredThatTheCalendarMayExist_ShowsTheTextAndTheLinkAndCreateWaitsForTheTick', async () => {
    // Arrange
    const mayExist = 'Google did not answer in a usable way, but it may have created the calendar all the same. Look in Google Calendar before you try again.';
    serveCalendarStep(google(), [], { [createKey]: { status: 503, body: { title: mayExist, calendarMayExist: true } } });
    await renderAt(landing);

    // Act
    await click(button(dialog(), 'Create'));
    const createAfterAnswer = button(dialog(), 'Create').disabled;
    await click(button(dialog(), 'Create'));
    const sentBeforeTick = calls(createKey).length;
    await click(checkbox(dialog(), 'I looked, the calendar is not there'));
    const createAfterTick = button(dialog(), 'Create').disabled;
    await click(button(dialog(), 'Create'));

    // Assert
    expect(alertText()).toContain(mayExist);
    const link = dialog().querySelector<HTMLAnchorElement>('.calendar-failure a') as HTMLAnchorElement;
    expect(link.textContent).toBe('Open Google Calendar');
    expect(link.target).toBe('_blank');
    expect(link.rel).toContain('noopener');
    expect(dialog().querySelector('.calendar-failure button')).toBeNull();
    expect(createAfterAnswer).toBe(true);
    expect(sentBeforeTick).toBe(1);
    expect(createAfterTick).toBe(false);
    expect(calls(createKey)).toHaveLength(2);
  });

  it('create_AnsweredAPlain503_OffersTryAgainAtOnce', async () => {
    // Arrange
    let answers = 0;
    serveCalendarStep(google(), [], {
      [createKey]: () => (++answers === 1 ? { status: 503, body: { title: 'Google cannot be reached right now. Try again in a moment.' } } : { status: 201, body: { id: 'calendar-clients-2', name: 'Clients' } }),
    });
    await renderAt(landing);

    // Act
    await click(button(dialog(), 'Create'));
    const shown = alertText();
    const tryAgainDisabled = button(dialog(), 'Try again').disabled;
    await click(button(dialog(), 'Try again'));

    // Assert
    expect(shown).toContain('Google cannot be reached right now. Try again in a moment.');
    expect(tryAgainDisabled).toBe(false);
    expect(calls(createKey)).toHaveLength(2);
    expect(dialog().textContent).toContain('CretFlow writes mirrored events to the calendar Clients.');
  });

  it('use_RequestRuns_ASecondClickSendsNothing', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => {};
    serveCalendarStep(ownedGoogle, ownedCalendars, { [targetKey]: () => new Promise<Answer>((resolve) => (answer = resolve)) });
    await renderAt(landing);
    await click(radio(dialog(), 'Clients'));
    const use = button(dialog(), 'Use this calendar');

    // Act
    await act(async () => {
      use.click();
      use.click();
    });
    await settle();
    const whileRunning = use.disabled;
    answer({ status: 204 });
    await settle();

    // Assert
    expect(whileRunning).toBe(true);
    expect(calls(targetKey)).toHaveLength(1);
  });

  it('use_AnsweredThatTheConnectionChanged_ReloadsTheListAndDropsAGoneSelection', async () => {
    // Arrange
    let answers = 0;
    serveCalendarStep(ownedGoogle, ownedCalendars, {
      [`GET /api/connections/${googleId}/calendars`]: () =>
        ++answers === 1 ? { status: 200, body: { calendars: ownedCalendars } } : { status: 200, body: { calendars: ownedCalendars.filter((calendar) => calendar.id !== 'calendar-clients-1') } },
      [targetKey]: { status: 409, body: { title: 'The connection changed.' } },
    });
    await renderAt(landing);
    await click(radio(dialog(), 'Clients'));
    await click(button(dialog(), 'Use this calendar'));

    // Act
    await click(button(dialog(), 'Try again'));

    // Assert
    expect(answers).toBe(2);
    expect(dialog().querySelectorAll('.calendar-list input')).toHaveLength(2);
    expect(button(dialog(), 'Use this calendar').disabled).toBe(true);
  });

  it('create_RequestRuns_ASecondClickSendsNothing', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => {};
    serveCalendarStep(google(), [], { [createKey]: () => new Promise<Answer>((resolve) => (answer = resolve)) });
    await renderAt(landing);
    const create = button(dialog(), 'Create');

    // Act
    await act(async () => {
      create.click();
      create.click();
    });
    await settle();
    const whileRunning = create.disabled;
    await click(create);
    answer({ status: 201, body: { id: 'calendar-clients-2', name: 'Clients' } });
    await settle();

    // Assert
    expect(whileRunning).toBe(true);
    expect(calls(createKey)).toHaveLength(1);
  });

  it.each([
    ['a 500 that Google created the calendar', { status: 500, body: { title: 'Google created the calendar, but CretFlow could not store it. Find it in Google Calendar before you try again.', calendarCreated: true, calendarId: 'calendar-clients-9' } }],
    ['a 409 without a state', { status: 409, body: { title: 'Google created the calendar, but the connection changed while CretFlow stored it. Delete the calendar in Google Calendar and try again.' } }],
  ] as const)('create_AnsweredWith%s_ShowsTheTextAndTheLinkAndCreateWaitsUntilItIsDeleted', async (_name, answer) => {
    // Arrange
    serveCalendarStep(google(), [], { [createKey]: answer });
    await renderAt(landing);

    // Act
    await click(button(dialog(), 'Create'));
    const createDisabled = button(dialog(), 'Create').disabled;
    await click(checkbox(dialog(), 'I deleted that calendar in Google Calendar'));

    // Assert
    expect(alertText()).toContain(answer.body.title);
    expect(alertText()).toContain('Delete that calendar in Google Calendar before you create one again.');
    expect(dialog().querySelector<HTMLAnchorElement>('.calendar-failure a')?.href).toBe('https://calendar.google.com/');
    expect(createDisabled).toBe(true);
    expect(button(dialog(), 'Create').disabled).toBe(false);
    expect(calls(createKey)).toHaveLength(1);
  });

  it('list_AnsweredThatGoogleRefused_OffersTryAgain', async () => {
    // Arrange
    let answers = 0;
    serveCalendarStep(ownedGoogle, ownedCalendars, {
      [`GET /api/connections/${googleId}/calendars`]: () =>
        ++answers === 1 ? { status: 502, body: { title: "Google refused CretFlow's access to the calendars. Try again; if this persists, re-authorize the connection." } } : { status: 200, body: { calendars: ownedCalendars } },
    });
    await renderAt(landing);

    // Act
    const shown = alertText();
    await click(button(dialog(), 'Try again'));

    // Assert
    expect(shown).toContain("Google refused CretFlow's access to the calendars.");
    expect(dialog().querySelectorAll('.calendar-list input')).toHaveLength(3);
  });

  it('calendar_AnsweredReauthorizationRequired_ShowsReauthorizeInPlaceOfTheListAndOpensAppDetails', async () => {
    // Arrange
    const setAside = google({ state: 'reauthorizationRequired', reason: 'grantRejected', providerCode: 'invalid_grant' });
    serveCalendarStep(ownedGoogle, ownedCalendars, {
      [`GET /api/connections/${googleId}/calendars`]: { status: 409, body: { title: 'The connection must be re-authorized.', state: 'reauthorizationRequired', reason: 'grantRejected' } },
    });
    await renderAt(landing);
    routes[`GET /api/connections/${googleId}`] = { status: 200, body: setAside };

    // Act
    const shown = alertText();
    const list = dialog().querySelector('.calendar-list');
    await click(button(dialog(), 'Re-authorize'));

    // Assert
    expect(shown).toContain('The connection must be re-authorized.');
    expect(list).toBeNull();
    expect(dialog().querySelector('h2')?.textContent).toBe('Re-authorize connection');
    expect(field(dialog(), 'Client ID').value).toBe(clientId);
    expect(field(dialog(), 'Client secret').value).toBe('');
  });

  it('calendar_InstanceNotActive_ShowsTheNoticeAndKeepsTheEnteredName', async () => {
    // Arrange
    serveCalendarStep(google(), [], { [createKey]: inactive });
    await renderAt(landing);
    await type(field(dialog(), 'Name of the new calendar'), 'Fabrikam');

    // Act
    await click(button(dialog(), 'Create'));
    const notice = dialog().querySelector('[role="alert"]')?.textContent;
    routes[createKey] = (body) => ({ status: 201, body: { id: 'calendar-fabrikam-1', name: (body as { name: string }).name } });
    await click(button(dialog(), 'Try again'));

    // Assert
    expect(notice).toContain('This CretFlow instance is not active.');
    expect(notice).toContain('Another instance holds the lease.');
    expect(calls(createKey)).toEqual([{ name: 'Fabrikam' }, { name: 'Fabrikam' }]);
    expect(dialog().textContent).toContain('CretFlow writes mirrored events to the calendar Fabrikam.');
  });

  it('calendar_ConnectionGone_ClosesTheWizardWithTheListsNotice', async () => {
    // Arrange
    serveCalendarStep(ownedGoogle, ownedCalendars, { [`GET /api/connections/${googleId}/calendars`]: { status: 404 } });

    // Act
    const page = await renderAt(landing);

    // Assert
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.textContent).toContain('That connection no longer exists. The list was reloaded.');
  });

  it('calendar_SessionEnded_TellsTheShell', async () => {
    // Arrange
    serveCalendarStep(ownedGoogle, ownedCalendars, { [`GET /api/connections/${googleId}/calendars`]: { status: 401 } });

    // Act
    await renderAt(landing);

    // Assert
    expect(sessionEnded).toHaveBeenCalled();
  });
});

describe('Google row', () => {
  it('render_GoogleConnection_ShowsTheAccessTheTargetAndTheGrantEnd', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [{ ...ownedGoogle, targetCalendarId: 'calendar-clients-1', targetCalendarName: 'Clients', grantExpiresAt: '2027-06-08T09:00:00Z' }] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const row = rowOf(page, 'Personal Google');
    expect(row.textContent).toContain('Google Calendar · calendar.events.owned · target Clients');
    expect(row.textContent).toContain('Access granted until 8 Jun 2027');
    expect(row.textContent).toContain('alex.example@example.com');
  });

  it.each([
    ['pending', ['Sign in', 'Update secret', 'Choose calendar', 'Rename', 'Remove'], 'Sign in'],
    ['reauthorizationRequired', ['Re-authorize', 'Update secret', 'Choose calendar', 'Rename', 'Remove'], 'Re-authorize'],
    ['connected', ['Re-authorize', 'Update secret', 'Choose calendar', 'Rename', 'Remove'], 'Choose calendar'],
  ] as const)('rowMenu_GoogleConnection%s_OffersTheSameActionsAsMicrosoft365', async (state, items, rowButton) => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [google({ state })] } } });
    const page = await renderAt('/connections');
    const row = rowOf(page, 'Personal Google');

    // Act
    await click(row.querySelector('[aria-haspopup="menu"]') as HTMLElement);

    // Assert
    expect([...page.querySelectorAll('[role="menuitem"]')].map((item) => item.textContent)).toEqual(items);
    const own = row.querySelector('.row-actions > button:not([aria-haspopup])');
    expect(own === null ? null : own.textContent).toBe(rowButton);
  });

  // S-053: a Google row names what Google refused in Google's term; a Microsoft 365 row keeps its app registration.
  it('render_GoogleRowWhoseClientWasRefused_NamesTheOAuthClient', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [google({ state: 'reauthorizationRequired', reason: 'clientRejected' })] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const row = rowOf(page, 'Personal Google');
    expect(row.textContent).toContain('Re-authorization requiredOAuth client refused');
    expect(row.textContent).not.toContain('App registration');
  });

  it('render_ConnectedGoogleRowWithoutTarget_OffersChooseCalendarAsItsButton', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [google()] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const own = rowOf(page, 'Personal Google').querySelector('.row-actions > button:not([aria-haspopup])');
    expect(own?.textContent).toBe('Choose calendar');
  });

  it('render_GoogleRowWithALongTarget_KeepsTheFullLineInTheTitle', async () => {
    // Arrange
    const long = 'Contoso planning calendar for the regional sales teams in the northern and eastern areas';
    server({ 'GET /api/connections': { status: 200, body: { connections: [{ ...ownedGoogle, targetCalendarId: 'calendar-1', targetCalendarName: long }] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const line = [...rowOf(page, 'Personal Google').querySelectorAll('[title]')].find((element) => element.getAttribute('title')?.includes(long));
    expect(line).toBeDefined();
    expect(line?.classList.contains('wrap-two')).toBe(true);
  });

  it('reauthorize_GoogleRow_OpensAppDetailsWithTheStoredValuesAndKeepsTheSecret', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [google({ state: 'reauthorizationRequired', reason: 'grantRejected' })] } },
      'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
      [`POST /api/connections/${googleId}/authorization`]: { status: 200, body: started },
    });
    const page = await renderAt('/connections');

    // Act
    await click(button(rowOf(page, 'Personal Google'), 'Re-authorize'));
    const values = {
      label: field(dialog(), 'Connection name').value,
      client: field(dialog(), 'Client ID').value,
      secret: field(dialog(), 'Client secret').value,
      created: radio(dialog(), 'Let CretFlow create its own calendar').checked,
    };
    await click(button(dialog(), 'Continue'));

    // Assert
    expect(values).toEqual({ label: 'Personal Google', client: clientId, secret: '', created: true });
    expect(calls(`POST /api/connections/${googleId}/authorization`)).toEqual([{ redirectChoice: 'public' }]);
    expect(dialog().textContent).toContain('Sign in again to Google');
  });

  it('reauthorize_GoogleRowWithATarget_MarksTheCalendarStepDoneOnlyOnceItIsReached', async () => {
    // Arrange
    const withTarget = google({ state: 'reauthorizationRequired', reason: 'grantRejected', targetCalendarId: 'calendar-clients-1', targetCalendarName: 'Clients' });
    server({
      'GET /api/connections': { status: 200, body: { connections: [withTarget] } },
      'GET /api/connections/setup/google': { status: 200, body: googleSetup() },
    });
    const page = await renderAt('/connections');

    // Act
    await click(button(rowOf(page, 'Personal Google'), 'Re-authorize'));

    // Assert: App details is the current step; the calendar step waits for the sign-in.
    const steps = [...dialog().querySelectorAll('.stepper li')].map((step) => step.className);
    expect(steps).toEqual(['done', 'current', '', '']);
  });

  it('updateSecret_GoogleRow_HasNoDateFieldAndSendsTheSecretOnce', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [google()] } },
      [`PUT /api/connections/${googleId}/secret`]: { status: 204 },
    });
    const page = await renderAt('/connections');
    await click(rowOf(page, 'Personal Google').querySelector('[aria-haspopup="menu"]') as HTMLElement);
    await click(button(page, 'Update secret'));

    // Act
    const dateField = dialog().querySelector('input[type="date"]');
    const prefilled = field(dialog(), 'New client secret').value;
    await type(field(dialog(), 'New client secret'), 'synthetic-secret-2');
    await click(button(dialog(), 'Save secret'));

    // Assert
    expect(dateField).toBeNull();
    expect(prefilled).toBe('');
    expect(calls(`PUT /api/connections/${googleId}/secret`)).toEqual([{ secret: 'synthetic-secret-2', secretExpiresOn: null }]);
  });

  it('chooseCalendar_RowMenu_OpensTheStepInTheDialogAndSavesTheTarget', async () => {
    // Arrange
    serveCalendarStep({ ...ownedGoogle, targetCalendarId: 'calendar-contoso-1', targetCalendarName: 'Contoso' }, ownedCalendars.map((calendar) => ({ ...calendar, target: calendar.id === 'calendar-contoso-1' })), {
      [targetKey]: { status: 204 },
    });
    const page = await renderAt('/connections');
    await click(rowOf(page, 'Personal Google').querySelector('[aria-haspopup="menu"]') as HTMLElement);

    // Act
    await click(button(page, 'Choose calendar'));
    const title = dialog().querySelector('h2')?.textContent;
    const current = radio(dialog(), 'Contoso').checked;
    await click(radio(dialog(), 'Clients'));
    await click(button(dialog(), 'Use this calendar'));
    await click(button(dialog(), 'Done'));

    // Assert
    expect(title).toBe('Choose calendar');
    expect(current).toBe(true);
    expect(calls(targetKey)).toEqual([{ calendarId: 'calendar-clients-1' }]);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });

  it('chooseCalendar_RowMenuCreateThenClose_ReloadsTheList', async () => {
    // Arrange
    serveCalendarStep(google({ targetCalendarId: 'calendar-clients-1', targetCalendarName: 'Clients' }), [], {
      [createKey]: (body) => ({ status: 201, body: { id: 'calendar-fabrikam-2', name: (body as { name: string }).name } }),
    });
    const page = await renderAt('/connections');
    await click(rowOf(page, 'Personal Google').querySelector('[aria-haspopup="menu"]') as HTMLElement);
    await click(button(page, 'Choose calendar'));
    const hint = dialog().textContent;
    await type(field(dialog(), 'Name of the new calendar'), 'Fabrikam');
    await click(button(dialog(), 'Create'));
    const readsBefore = calls('GET /api/connections').length;

    // Act
    await click(dialog().querySelector('[aria-label="Close"]') as HTMLElement);

    // Assert
    expect(hint).toContain('The new calendar replaces the current target.');
    expect(calls(targetKey)).toHaveLength(0);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(calls('GET /api/connections').length).toBe(readsBefore + 1);
  });
});
