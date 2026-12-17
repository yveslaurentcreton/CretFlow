import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthorizationState, Connection, Microsoft365Setup } from '../../api/connections';
import { Connections } from './Connections';

// The connections screen against a fake API: fetch is replaced and answers per "METHOD /path", as in App.test.tsx.

type Answer = { status: number; body?: unknown };
type Route = Answer | ((body: unknown) => Answer);

const contosoId = '00000000-0000-0000-0000-000000000011';
const fabrikamId = '00000000-0000-0000-0000-000000000012';
const northwindId = '00000000-0000-0000-0000-000000000013';
const authorizationId = '00000000-0000-0000-0000-000000000031';
const tenantId = '00000000-0000-0000-0000-0000000000a1';
const clientId = '00000000-0000-0000-0000-0000000000b1';

const inactive: Answer = {
  status: 503,
  body: { title: 'This CretFlow instance is not active.', detail: 'Another instance holds the lease.', reason: 'instanceNotActive' },
};

function connection(overrides: Partial<Connection> = {}): Connection {
  return {
    id: fabrikamId,
    provider: 'microsoft365',
    label: 'Fabrikam',
    providerSettings: { clientId, tenantId, shape: 'web', calendarAccess: null, redirectChoice: 'public' },
    accountName: 'mirror@fabrikam.example.com',
    state: 'connected',
    reason: null,
    providerCode: null,
    secretSet: true,
    secretExpiresOn: '2027-06-30',
    warning: null,
    secretExpiry: null,
    grantedScopes: ['offline_access', 'openid', 'profile', 'https://graph.microsoft.com/Calendars.ReadBasic'],
    requiredScopes: ['offline_access', 'openid', 'profile', 'https://graph.microsoft.com/Calendars.ReadBasic'],
    consentedAt: '2026-12-01T09:00:00Z',
    lastRefreshAt: '2026-12-10T09:00:00Z',
    grantExpiresAt: null,
    targetCalendarId: null,
    targetCalendarName: null,
    usedBy: [],
    ...overrides,
  };
}

const contoso = connection({
  id: contosoId,
  label: 'Contoso',
  accountName: 'mirror@contoso.example.com',
  secretExpiresOn: '2026-12-31',
  warning: 'secretExpiresSoon',
});

const northwind = connection({
  id: northwindId,
  label: 'Northwind Traders',
  accountName: 'mirror@northwind.example.com',
  state: 'reauthorizationRequired',
  reason: 'grantRejected',
  providerCode: 'AADSTS700082',
});

const setup: Microsoft365Setup = {
  shapes: [
    { name: 'web', platform: 'Web', redirectUri: 'https://cretflow.example.com/oauth/callback', completion: 'automatic', allowed: true, notAllowedReason: null },
    { name: 'public', platform: 'Mobile and desktop applications', redirectUri: 'http://localhost', completion: 'pasteBack', allowed: true, notAllowedReason: null },
  ],
  permissions: [
    { name: 'Calendars.ReadBasic', meaning: 'Read events without the meeting body. The default.' },
    { name: 'offline_access', meaning: 'Stay signed in (refresh token).' },
    { name: 'openid', meaning: 'Sign the user in.' },
    { name: 'profile', meaning: 'Show which account is connected.' },
  ],
};

const started = {
  authorizationId,
  authorizationUrl: 'https://login.example.com/authorize?state=sample-state-1',
  redirectUri: 'https://cretflow.example.com/oauth/callback',
  completion: 'automatic',
  expiresAt: '2026-12-10T10:10:00Z',
};

function failure(overrides: Partial<AuthorizationState> = {}): AuthorizationState {
  return {
    authorizationId,
    connectionId: fabrikamId,
    status: 'failed',
    expiresAt: '2026-12-10T10:10:00Z',
    reason: 'providerError',
    providerCode: 'AADSTS90094',
    providerError: 'access_denied',
    description: 'AADSTS90094: Admin consent is required.',
    explanation: 'An administrator of the tenant has to approve the permissions.',
    action: 'Ask an administrator of the tenant to grant admin consent.',
    guideSection: 'what-to-ask-the-tenants-administrator',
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
    const answer = typeof route === 'function' ? route(body) : (route ?? { status: 404 });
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

// Kept before any test fakes the timers, so settling still works with fake timers.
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

function errorOf(input: HTMLInputElement): string | undefined {
  const ids = input.getAttribute('aria-describedby')?.split(' ') ?? [];
  return ids.map((id) => document.getElementById(id)).find((element) => element?.getAttribute('role') === 'alert')?.textContent ?? undefined;
}

// A frame that comes before React has rendered the state set together with a focus request: the callback runs at
// once, while the page still shows the state before.
function frameBeforeTheRender() {
  vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
    callback(0);
    return 0;
  });
}

async function openWizardAtDetails(page: HTMLElement) {
  await click(button(page, 'Add connection'));
  await click(button(dialog(), 'Continue'));
}

async function fillDetails(values: { label?: string; tenant?: string; client?: string }) {
  const scope = dialog();
  if (values.label !== undefined) {
    await type(field(scope, 'Connection name'), values.label);
  }

  await type(field(scope, 'Directory (tenant) ID'), values.tenant ?? tenantId);
  await type(field(scope, 'Application (client) ID'), values.client ?? clientId);
}

async function chooseShape(name: 'web' | 'public') {
  const radio = dialog().querySelector<HTMLInputElement>(`input[type="radio"][value="${name}"]`);
  await click(radio as HTMLInputElement);
}

async function submitDetails() {
  await click(button(dialog(), 'Continue'));
}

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

describe('Connections list', () => {
  it('render_ThreeConnections_ShowsStatesBannerActionsAndNoFlows', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [contoso, connection(), northwind] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const banner = page.querySelector('.banner.warn');
    expect(banner?.textContent).toContain('The Contoso client secret expires on 31 Dec 2026.');
    expect(button(banner as HTMLElement, 'Update secret')).toBeDefined();

    const contosoRow = rowOf(page, 'Contoso');
    expect(contosoRow.querySelector('.badge.warn')?.textContent).toBe('Secret expires soon');
    expect(contosoRow.textContent).toContain('21 days left');
    expect(button(contosoRow, 'Update secret')).toBeDefined();

    const fabrikamRow = rowOf(page, 'Fabrikam');
    expect(fabrikamRow.querySelector('.badge.ok')?.textContent).toBe('Connected');
    expect(fabrikamRow.querySelector('.row-actions > button:not([aria-haspopup])')).toBeNull();
    expect(fabrikamRow.textContent).toContain('Calendars.ReadBasic');

    const northwindRow = rowOf(page, 'Northwind Traders');
    expect(northwindRow.querySelector('.badge.danger')?.textContent).toBe('Re-authorization required');
    expect(northwindRow.textContent).toContain('AADSTS700082');
    expect(button(northwindRow, 'Re-authorize').className).toContain('primary');

    for (const row of page.querySelectorAll('tbody tr')) {
      expect(row.textContent).toContain('No flows yet');
    }
  });

  it('render_ConnectionsUsedByFlows_ShowsTheFlowsByName', async () => {
    // Arrange
    const usedBy = [
      { id: '00000000-0000-0000-0000-0000000000f1', name: 'Contoso mirror' },
      { id: '00000000-0000-0000-0000-0000000000f2', name: 'Fabrikam mirror' },
    ];
    server({ 'GET /api/connections': { status: 200, body: { connections: [connection({ usedBy }), northwind] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const fabrikamCell = rowOf(page, 'Fabrikam').querySelector('.used-by');
    expect(fabrikamCell?.textContent).toBe('Contoso mirror, Fabrikam mirror');
    expect(fabrikamCell?.className).not.toContain('muted');
    expect(rowOf(page, 'Northwind Traders').querySelector('.used-by')?.textContent).toBe('No flows yet');
  });

  it('render_PendingConnection_OffersSignIn', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [connection({ state: 'pending', accountName: null, lastRefreshAt: null })] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    const row = rowOf(page, 'Fabrikam');
    expect(row.querySelector('.badge.neutral')?.textContent).toBe('Pending');
    expect(button(row, 'Sign in')).toBeDefined();
  });

  it('render_NoConnections_ShowsTheEmptyStateWithAddButton', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('No connections yet');
    expect(page.querySelectorAll('button.primary')).toHaveLength(2);
    expect(page.querySelector('.connections-foot')?.textContent).toContain('https://cretflow.example.com/oauth/callback');
  });

  it('render_InstanceNotActive_ShowsTheServerTextAndRetryBringsTheListBack', async () => {
    // Arrange
    server({ 'GET /api/connections': inactive });
    const page = await renderAt('/connections');

    // Act
    const shownWhileInactive = page.querySelector('[role="alert"]')?.textContent;
    routes['GET /api/connections'] = { status: 200, body: { connections: [connection()] } };
    await click(button(page, 'Try again'));

    // Assert
    expect(shownWhileInactive).toContain('This CretFlow instance is not active.');
    expect(shownWhileInactive).toContain('Another instance holds the lease.');
    expect(rowOf(page, 'Fabrikam')).toBeDefined();
  });

  it('render_RequestFails_ShowsTheUnavailableNotice', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 500 } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    expect(page.querySelector('[role="alert"] b')?.textContent).toBeTruthy();
    expect(page.querySelector('table')).toBeNull();
  });

  it('render_SessionEnded_TellsTheShell', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 401 } });

    // Act
    await renderAt('/connections');

    // Assert
    expect(sessionEnded).toHaveBeenCalled();
  });

  it('render_InvalidSignInAddress_ShowsNoticeAndClearsTheQuery', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [] } } });

    // Act
    const page = await renderAt('/connections?authorization=invalid');

    // Assert
    expect(page.textContent).toContain('This sign-in could not be used.');
    expect(window.location.search).toBe('');
  });

  it('render_ConnectionAddress_FocusesThatRow', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [contoso, connection(), northwind] } } });
    Element.prototype.scrollIntoView = vi.fn();

    // Act
    const page = await renderAt(`/connections/${northwindId}`);

    // Assert
    expect(document.activeElement).toBe(rowOf(page, 'Northwind Traders'));
    expect(window.location.pathname).toBe(`/connections/${northwindId}`);
    expect(window.location.search).toBe('');
  });

  // S-053: a Microsoft 365 row names its app registration; a Google row names the OAuth client (GoogleConnections.test).
  it('render_Microsoft365RowWhoseClientWasRefused_NamesTheAppRegistration', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [{ ...northwind, reason: 'clientRejected', providerCode: 'AADSTS7000222' }] } } });

    // Act
    const page = await renderAt('/connections');

    // Assert
    expect(rowOf(page, 'Northwind Traders').textContent).toContain('Re-authorization requiredApp registration refused · AADSTS7000222');
  });

  it.each([
    ['pending', 'Sign in'],
    ['reauthorizationRequired', 'Re-authorize'],
    ['connected', 'Re-authorize'],
  ] as const)('rowMenu_Connection%s_NamesTheSignInAs%s', async (state, name) => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [connection({ state })] } } });
    const page = await renderAt('/connections');

    // Act
    await click(page.querySelector('[aria-haspopup="menu"]') as HTMLElement);

    // Assert
    expect(page.querySelector('[role="menuitem"]')?.textContent).toBe(name);
  });

  it('rowMenu_Keyboard_MovesBetweenItemsAndEscapeReturnsFocus', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [connection()] } } });
    const page = await renderAt('/connections');
    const more = page.querySelector<HTMLButtonElement>('[aria-haspopup="menu"]') as HTMLButtonElement;

    // Act
    await click(more);
    const items = [...page.querySelectorAll<HTMLElement>('[role="menuitem"]')].map((item) => item.textContent);
    const firstFocused = document.activeElement?.textContent;
    await key(document.activeElement as Element, 'End');
    const lastFocused = document.activeElement?.textContent;
    await key(document.activeElement as Element, 'ArrowDown');
    const wrapped = document.activeElement?.textContent;
    await key(document.activeElement as Element, 'Escape');

    // Assert
    expect(items).toEqual(['Re-authorize', 'Update secret', 'Rename', 'Remove']);
    expect(firstFocused).toBe('Re-authorize');
    expect(lastFocused).toBe('Remove');
    expect(wrapped).toBe('Re-authorize');
    expect(page.querySelector('[role="menu"]')).toBeNull();
    expect(document.activeElement).toBe(more);
  });
});

describe('Add connection wizard', () => {
  beforeEach(() => {
    server({
      'GET /api/connections': { status: 200, body: { connections: [] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
      'POST /api/connections': (body) => ({ status: 201, body: connection({ ...(body as Partial<Connection>), state: 'pending', accountName: null }) }),
      [`POST /api/connections/${fabrikamId}/authorization`]: { status: 200, body: started },
    });
  });

  it('appDetails_Setup_ShowsTheServerRedirectUriAndFourPermissions', async () => {
    // Arrange
    const page = await renderAt('/connections');
    const writeText = vi.fn(async () => {});
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });

    // Act
    await openWizardAtDetails(page);
    await click(button(dialog(), 'Copy'));

    // Assert
    expect(dialog().querySelector('.copy-field code')?.textContent).toBe('https://cretflow.example.com/oauth/callback');
    expect([...dialog().querySelectorAll('.perms code')].map((code) => code.textContent)).toEqual(['Calendars.ReadBasic', 'offline_access', 'openid', 'profile']);
    expect(writeText).toHaveBeenCalledWith('https://cretflow.example.com/oauth/callback');
    expect(dialog().textContent).toContain('Copied');
  });

  // S-056: the button that leaves the first step and the one that sends "App details" are two elements. As one element,
  // React turned the clicked button into the submit button of the next step's form while the click was handled, and a
  // browser then submitted that empty form: every field showed its error on arrival. jsdom does not submit there, so
  // this checks the elements; the end-to-end test checks the arrival in a real browser, for both providers.
  it('appDetails_ContinueOfTheFirstStep_IsNotTheButtonThatSendsTheDetails', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await click(button(page, 'Add connection'));
    const leaving = button(dialog(), 'Continue');

    // Act
    await click(leaving);

    // Assert
    const sending = button(dialog(), 'Continue');
    expect(sending.getAttribute('type')).toBe('submit');
    expect(sending).not.toBe(leaving);
    expect(leaving.isConnected).toBe(false);
    expect(dialog().querySelectorAll('.field-error')).toHaveLength(0);
  });

  // Since the first step's button goes with its step, the focus it held would fall to the page behind the dialog. It
  // goes to the first control of "App details", as at every other change of step.
  it('appDetails_ReachedFromTheFirstStep_TheFocusGoesToItsFirstControl', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await click(button(page, 'Add connection'));
    const leaving = button(dialog(), 'Continue');
    act(() => leaving.focus());

    // Act
    await click(leaving);

    // Assert
    expect(document.activeElement).toBe(field(dialog(), 'Connection name'));
  });

  it('appDetails_PublicShape_HasNoSecretFieldAndShowsItsRedirectUri', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);

    // Act
    await chooseShape('public');

    // Assert
    expect(dialog().querySelector('input[type="password"]')).toBeNull();
    expect(dialog().querySelector('.copy-field code')?.textContent).toBe('http://localhost');
  });

  it('appDetails_NotAGuid_ShowsTheErrorAtTheFieldWithoutARequest', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam', tenant: 'contoso.example.com' });

    // Act
    await submitDetails();

    // Assert
    const tenant = field(dialog(), 'Directory (tenant) ID');
    expect(tenant.getAttribute('aria-invalid')).toBe('true');
    expect(errorOf(tenant)).toBeTruthy();
    expect(calls('POST /api/connections')).toHaveLength(0);
  });

  it('appDetails_ServerRefusesTheSecret_ShowsItsMessageAtTheSecretField', async () => {
    // Arrange
    routes['POST /api/connections'] = { status: 400, body: { title: 'One or more validation errors occurred.', errors: { secret: ['The Web platform requires a client secret.'] } } };
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });

    // Act
    await submitDetails();

    // Assert
    expect(errorOf(field(dialog(), 'Client secret'))).toBe('The Web platform requires a client secret.');
  });

  it('appDetails_DoubleSubmit_SendsOneRequestAndReachesSignIn', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');
    const submit = button(dialog(), 'Continue');

    // Act
    await act(async () => {
      submit.click();
      submit.click();
    });
    await settle();

    // Assert
    expect(calls('POST /api/connections')).toHaveLength(1);
    expect(calls('POST /api/connections')[0]).toMatchObject({ label: 'Fabrikam', provider: 'microsoft365', secret: 'synthetic-secret-1', providerSettings: { shape: 'web', redirectChoice: 'public' } });
    const link = dialog().querySelector<HTMLAnchorElement>('a.btn.primary') as HTMLAnchorElement;
    expect(link.href).toBe(started.authorizationUrl);
    expect(link.target).toBe('_blank');
    expect(link.rel).toContain('noopener');
    expect(window.location.href).not.toContain('synthetic-secret-1');
  });

  it('appDetails_FrameBeforeTheRender_FocusesTheSignInLinkOfTheNextStep', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');
    frameBeforeTheRender();

    // Act
    await submitDetails();

    // Assert
    expect(dialog().textContent).toContain('Sign in to Microsoft 365');
    expect(document.activeElement).toBe(dialog().querySelector('a.btn.primary'));
  });

  it('back_FromAppDetails_KeepsTheEnteredValues', async () => {
    // Arrange
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });

    // Act
    await click(button(dialog(), 'Back'));
    await click(button(dialog(), 'Continue'));

    // Assert
    expect(field(dialog(), 'Connection name').value).toBe('Fabrikam');
    expect(field(dialog(), 'Directory (tenant) ID').value).toBe(tenantId);
  });

  it('appDetails_RequestRuns_DisablesContinue', async () => {
    // Arrange
    let answer: (value: Response) => void = () => {};
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');
    const plain = fetchMock.getMockImplementation();
    fetchMock.mockImplementation((input: RequestInfo | URL, init?: RequestInit) =>
      init?.method === 'POST' && String(input) === '/api/connections' ? new Promise<Response>((resolve) => (answer = resolve)) : (plain as (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>)(input, init),
    );

    // Act
    await click(button(dialog(), 'Continue'));
    const whileRunning = (dialog().querySelector('button[type="submit"]') as HTMLButtonElement).disabled;
    answer(new Response(JSON.stringify(connection({ state: 'pending' })), { status: 201 }));
    await settle();

    // Assert
    expect(whileRunning).toBe(true);
    expect(dialog().textContent).toContain('Sign in to Microsoft 365');
  });

  it('dialog_Keyboard_TrapsTabEscapeClosesAndFocusReturns', async () => {
    // Arrange
    const page = await renderAt('/connections');
    const opener = button(page, 'Add connection');
    opener.focus();
    await click(opener);
    const box = dialog();
    const title = document.getElementById(box.getAttribute('aria-labelledby') ?? '')?.textContent;

    // Act
    const focusable = [...box.querySelectorAll<HTMLElement>('button:not([disabled]), input:not([disabled])')];
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    last.focus();
    await key(last, 'Tab');
    const afterTab = document.activeElement;
    first.focus();
    await key(first, 'Tab', true);
    const afterShiftTab = document.activeElement;
    await key(document.activeElement as Element, 'Escape');

    // Assert
    expect(box.getAttribute('aria-modal')).toBe('true');
    expect(title).toBe('Add connection');
    expect(afterTab).toBe(first);
    expect(afterShiftTab).toBe(last);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(document.activeElement).toBe(opener);
  });

  it('appDetails_InstanceNotActive_KeepsTheValuesAndRetryContinues', async () => {
    // Arrange
    routes['POST /api/connections'] = inactive;
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');

    // Act
    await submitDetails();
    const notice = dialog().querySelector('[role="alert"]')?.textContent;
    routes['POST /api/connections'] = (body) => ({ status: 201, body: connection({ ...(body as Partial<Connection>), state: 'pending' }) });
    await click(button(dialog(), 'Try again'));

    // Assert
    expect(notice).toContain('This CretFlow instance is not active.');
    expect(calls('POST /api/connections')[1]).toMatchObject({ label: 'Fabrikam', secret: 'synthetic-secret-1' });
    expect(dialog().textContent).toContain('Sign in to Microsoft 365');
  });

  it('signIn_Polling_AsksOnlyWhileThePageIsVisible', async () => {
    // Arrange
    let visibility = 'visible';
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => visibility });
    const stateKey = `GET /api/connections/${fabrikamId}/authorization/${authorizationId}`;
    routes[stateKey] = { status: 200, body: { ...failure(), status: 'pending', reason: null } };
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });
    await type(field(dialog(), 'Client secret'), 'synthetic-secret-1');
    await submitDetails();
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'], now: new Date('2026-12-10T10:00:00Z') });

    // Act
    await click(dialog().querySelector('a.btn.primary') as HTMLElement);
    await act(async () => vi.advanceTimersByTimeAsync(2100));
    const whileVisible = calls(stateKey).length;
    visibility = 'hidden';
    await act(async () => vi.advanceTimersByTimeAsync(10000));
    const whileHidden = calls(stateKey).length;
    visibility = 'visible';
    routes[stateKey] = { status: 200, body: failure() };
    await act(async () => {
      document.dispatchEvent(new Event('visibilitychange'));
      await vi.advanceTimersByTimeAsync(10);
    });

    // Assert
    expect(whileVisible).toBe(1);
    expect(whileHidden).toBe(1);
    expect(calls(stateKey)).toHaveLength(2);
    expect(dialog().textContent).toContain('Microsoft refused the sign-in');
  });
});

// The shape App details preselects follows CretFlow's public URL as the server's setup facts describe it (S-053): at
// http://localhost the server says that Mobile and desktop returns by itself, and needs no secret there.
describe('The preselected shape', () => {
  const localhostRedirect = 'http://localhost/cretflow/oauth/callback';

  // What the server answers for a public URL: Web allowed or not, and whether Mobile and desktop returns by itself.
  function setupFor(web: { allowed: boolean; redirectUri: string }, mobileAndDesktop: 'automatic' | 'pasteBack'): Microsoft365Setup {
    return {
      shapes: [
        {
          name: 'web',
          platform: 'Web',
          redirectUri: web.redirectUri,
          completion: 'automatic',
          allowed: web.allowed,
          notAllowedReason: web.allowed ? null : 'Microsoft accepts an http redirect URI only for localhost. Give CretFlow an https public URL, or choose Mobile and desktop.',
        },
        { name: 'public', platform: 'Mobile and desktop applications', redirectUri: localhostRedirect, completion: mobileAndDesktop, allowed: true, notAllowedReason: null },
      ],
      permissions: setup.permissions,
    };
  }

  // As the server answers for http://localhost:8080, http://LOCALHOST:8080 and http://localhost.
  const atLocalhost = setupFor({ allowed: true, redirectUri: 'http://localhost:8080/oauth/callback' }, 'automatic');

  function serve(facts: Microsoft365Setup, connections: Connection[] = []) {
    server({
      'GET /api/connections': { status: 200, body: { connections } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: facts },
      'POST /api/connections': (body) => ({ status: 201, body: connection({ ...(body as Partial<Connection>), state: 'pending', accountName: null }) }),
      [`POST /api/connections/${fabrikamId}/authorization`]: { status: 200, body: { ...started, redirectUri: 'http://localhost:8080/cretflow/oauth/callback' } },
    });
  }

  function shape(name: 'web' | 'public'): HTMLInputElement {
    return dialog().querySelector<HTMLInputElement>(`input[type="radio"][value="${name}"]`) as HTMLInputElement;
  }

  it('appDetails_PublicUrlOnLocalhost_PreselectsMobileAndDesktopWithoutASecretField', async () => {
    // Arrange
    serve(atLocalhost);
    const page = await renderAt('/connections');

    // Act
    await openWizardAtDetails(page);

    // Assert
    expect(shape('public').checked).toBe(true);
    expect(shape('web').checked).toBe(false);
    expect(shape('web').disabled).toBe(false);
    expect(dialog().querySelector('input[type="password"]')).toBeNull();
    expect(dialog().querySelector('.copy-field code')?.textContent).toBe(localhostRedirect);
    expect(dialog().textContent).toContain('No secret to store or renew. Sign-in opens Microsoft in your browser, and you return here automatically.');
  });

  it('appDetails_PublicUrlOnLocalhost_WebIsOneClickAwayWithItsSecretField', async () => {
    // Arrange
    serve(atLocalhost);
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);

    // Act
    await chooseShape('web');

    // Assert
    expect(shape('web').checked).toBe(true);
    expect(field(dialog(), 'Client secret').type).toBe('password');
    expect(dialog().querySelector('.copy-field code')?.textContent).toBe('http://localhost:8080/oauth/callback');
  });

  it('appDetails_PublicUrlOnLocalhost_CreatesTheConnectionWithoutASecret', async () => {
    // Arrange
    serve(atLocalhost);
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await fillDetails({ label: 'Fabrikam' });

    // Act
    await submitDetails();

    // Assert
    expect(calls('POST /api/connections')).toEqual([
      expect.objectContaining({ provider: 'microsoft365', secret: null, secretExpiresOn: null, providerSettings: expect.objectContaining({ shape: 'public', redirectChoice: 'localhost' }) }),
    ]);
    expect(calls(`POST /api/connections/${fabrikamId}/authorization`)).toEqual([{ redirectChoice: 'localhost' }]);
  });

  it('appDetails_ShapeChosenThenBackAndContinue_KeepsTheChosenShape', async () => {
    // Arrange
    serve(atLocalhost);
    const page = await renderAt('/connections');
    await openWizardAtDetails(page);
    await chooseShape('web');

    // Act
    await click(button(dialog(), 'Back'));
    await click(button(dialog(), 'Continue'));

    // Assert
    expect(shape('web').checked).toBe(true);
    expect(field(dialog(), 'Client secret').type).toBe('password');
  });

  it.each([
    ['an HTTPS public URL', setup],
    ['https://localhost:8443, where Mobile and desktop does not return by itself', setupFor({ allowed: true, redirectUri: 'https://localhost:8443/oauth/callback' }, 'pasteBack')],
    ['http://localhost:8080/cretflow, a path CretFlow does not run at the localhost redirect under', setupFor({ allowed: true, redirectUri: 'http://localhost:8080/cretflow/oauth/callback' }, 'pasteBack')],
  ])('appDetails_%s_PreselectsWebWithItsSecretField', async (_name, facts) => {
    // Arrange
    serve(facts);
    const page = await renderAt('/connections');

    // Act
    await openWizardAtDetails(page);

    // Assert
    expect(shape('web').checked).toBe(true);
    expect(field(dialog(), 'Client secret').type).toBe('password');
  });

  it.each([
    ['http://127.0.0.1:8080', 'http://127.0.0.1:8080/oauth/callback'],
    ['http://[::1]:8080', 'http://[::1]:8080/oauth/callback'],
  ])('appDetails_LoopbackAddress%s_PreselectsMobileAndDesktopTheOnlyAllowedShape', async (_publicUrl, webRedirect) => {
    // Arrange: the server treats only the name localhost as local, so Web is not allowed and the sign-in is pasted back.
    serve(setupFor({ allowed: false, redirectUri: webRedirect }, 'pasteBack'));
    const page = await renderAt('/connections');

    // Act
    await openWizardAtDetails(page);

    // Assert
    expect(shape('public').checked).toBe(true);
    expect(shape('web').disabled).toBe(true);
    expect(dialog().textContent).toContain('No secret to store or renew. Sign-in opens Microsoft in your browser and lands on a localhost address that does not load');
  });

  it('reauthorize_WebConnectionAtLocalhost_KeepsItsShape', async () => {
    // Arrange
    serve(atLocalhost, [northwind]);
    routes[`POST /api/connections/${northwindId}/authorization`] = { status: 200, body: started };
    const page = await renderAt('/connections');

    // Act
    await click(button(rowOf(page, 'Northwind Traders'), 'Re-authorize'));
    const web = shape('web').checked;
    const secret = field(dialog(), 'Client secret').value;
    await submitDetails();

    // Assert
    expect(web).toBe(true);
    expect(secret).toBe('');
    expect(calls(`POST /api/connections/${northwindId}/authorization`)).toEqual([{ redirectChoice: 'public' }]);
  });

  it('reauthorize_DesktopConnectionAtAnHttpsPublicUrl_KeepsItsShape', async () => {
    // Arrange
    const desktop = connection({ id: northwindId, label: 'Northwind Traders', state: 'reauthorizationRequired', reason: 'grantRejected', secretSet: false, secretExpiresOn: null, providerSettings: { clientId, tenantId, shape: 'public', calendarAccess: null, redirectChoice: 'localhost' } });
    serve(setup, [desktop]);
    routes[`POST /api/connections/${northwindId}/authorization`] = { status: 200, body: started };
    const page = await renderAt('/connections');

    // Act
    await click(button(rowOf(page, 'Northwind Traders'), 'Re-authorize'));
    const chosen = shape('public').checked;
    await submitDetails();

    // Assert
    expect(chosen).toBe(true);
    expect(dialog().querySelector('input[type="password"]')).toBeNull();
    expect(calls(`POST /api/connections/${northwindId}/authorization`)).toEqual([{ redirectChoice: 'localhost' }]);
  });
});

describe('Sign-in outcome', () => {
  const landing = `/connections/${fabrikamId}?authorization=${authorizationId}`;

  function serverWith(outcome: AuthorizationState, current: Connection = connection({ state: 'pending', accountName: null })) {
    server({
      'GET /api/connections': { status: 200, body: { connections: [current] } },
      [`GET /api/connections/${fabrikamId}`]: { status: 200, body: current },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
      [`GET /api/connections/${fabrikamId}/authorization/${authorizationId}`]: { status: 200, body: outcome },
      [`POST /api/connections/${fabrikamId}/authorization`]: { status: 200, body: started },
    });
  }

  it('landing_ProviderRefused_ShowsCodeExplanationGuideLinkAndClearsTheQuery', async () => {
    // Arrange
    serverWith(failure());

    // Act
    await renderAt(landing);

    // Assert
    const box = dialog();
    expect(window.location.search).toBe('');
    expect(box.querySelector('.chip')?.textContent).toBe('AADSTS90094');
    expect(box.querySelector('.error-head b')?.textContent).toBe('An administrator of the tenant has to approve the permissions.');
    expect(box.textContent).toContain('Ask an administrator of the tenant to grant admin consent.');
    const guide = box.querySelector<HTMLAnchorElement>('.guide-line a') as HTMLAnchorElement;
    expect(guide.textContent).toBe('What to ask the tenant’s administrator');
    expect(guide.href).toBe('https://github.com/yveslaurentcreton/CretFlow/blob/v1.2.3/docs/microsoft365-setup.md#what-to-ask-the-tenants-administrator');
    expect(guide.rel).toContain('noopener');
    expect(box.querySelector('details.ask-it')?.hasAttribute('open')).toBe(true);
  });

  it('landing_ProviderRefused_TheAskPanelLinksToItsGuideSectionAtTheTagOfTheRunningVersion', async () => {
    // Arrange
    serverWith(failure());

    // Act
    await renderAt(landing);

    // Assert
    const panel = dialog().querySelector('details.ask-it') as HTMLElement;
    const readMore = [...panel.querySelectorAll<HTMLAnchorElement>('a')].find((link) => link.textContent === 'Read more in the setup guide.');
    expect(panel.querySelector('summary')?.textContent).toBe('What to ask the tenant’s administrator');
    expect(readMore?.href).toBe('https://github.com/yveslaurentcreton/CretFlow/blob/v1.2.3/docs/microsoft365-setup.md#what-to-ask-the-tenants-administrator');
  });

  it('landing_UnknownCode_ShowsWhatMicrosoftSaid', async () => {
    // Arrange
    serverWith(failure({ providerCode: 'AADSTS99999', explanation: null, action: null, guideSection: null, description: 'AADSTS99999: Something new.' }));

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).toContain('Microsoft said: “AADSTS99999: Something new.”');
    expect(dialog().querySelector<HTMLAnchorElement>('.guide-line a')?.href).toContain('#troubleshooting');
  });

  it('copyForIt_ProviderError_CopiesCodeExplanationAndPermissionsOnly', async () => {
    // Arrange
    serverWith(failure());
    const writeText = vi.fn(async () => {});
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
    await renderAt(landing);

    // Act
    await click(button(dialog(), 'Copy for the administrator'));

    // Assert
    expect(writeText).toHaveBeenCalledWith(
      'AADSTS90094: An administrator of the tenant has to approve the permissions. Ask an administrator of the tenant to grant admin consent. Permissions: Calendars.ReadBasic, offline_access, openid, profile.',
    );
  });

  // S-058: "Copied" is shorter than the button's label. The button keeps the width it had until its label is back, so a
  // row of buttons that wrapped at a narrow width does not move under the owner's eyes.
  it('copyForIt_WhileItSaysCopied_TheButtonKeepsItsWidth', async () => {
    // Arrange
    serverWith(failure());
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: vi.fn(async () => {}) } });
    await renderAt(landing);
    const copy = button(dialog(), 'Copy for the administrator');
    vi.spyOn(copy, 'getBoundingClientRect').mockReturnValue({ width: 205, height: 28 } as DOMRect);
    const before = copy.style.minWidth;
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });

    // Act
    await click(copy);
    const whileCopied = { label: copy.textContent, minWidth: copy.style.minWidth };
    await act(async () => {
      vi.advanceTimersByTime(2500);
    });

    // Assert
    expect(before).toBe('');
    expect(whileCopied).toEqual({ label: 'Copied', minWidth: '205px' });
    expect({ label: copy.textContent, minWidth: copy.style.minWidth }).toEqual({ label: 'Copy for the administrator', minWidth: '' });
  });

  it('landing_AccountMismatch_ShowsTheServerTextAndTheRowKeepsTheOldAccount', async () => {
    // Arrange
    serverWith(
      failure({ reason: 'accountMismatch', providerCode: null, providerError: null, description: null, explanation: 'Sign in with the account this connection already uses.', action: null, guideSection: null }),
      connection({ state: 'reauthorizationRequired', reason: 'grantRejected', accountName: 'mirror@fabrikam.example.com' }),
    );
    const page = await renderAt(landing);

    // Act
    const shown = dialog().textContent;
    await key(dialog(), 'Escape');

    // Assert
    expect(shown).toContain('The connection was not completed');
    expect(shown).toContain('Sign in with the account this connection already uses.');
    expect(rowOf(page, 'Fabrikam').textContent).toContain('mirror@fabrikam.example.com');
  });

  it('landing_Completed_ShowsDone', async () => {
    // Arrange
    serverWith({ ...failure(), status: 'completed', reason: null }, connection());

    // Act
    await renderAt(landing);

    // Assert
    expect(dialog().textContent).toContain('Fabrikam is connected');
    expect(dialog().textContent).toContain('mirror@fabrikam.example.com');
  });

  it('startAgain_DetailsRefusedWithAFrameBeforeTheRender_FocusesTheRefusedField', async () => {
    // Arrange
    serverWith({ ...failure(), status: 'expired', reason: null });
    routes[`POST /api/connections/${fabrikamId}/authorization`] = {
      status: 400,
      body: { title: 'One or more validation errors occurred.', errors: { 'providerSettings.clientId': ['This application is not registered in the tenant.'] } },
    };
    await renderAt(landing);
    frameBeforeTheRender();

    // Act
    await click(button(dialog(), 'Start the sign-in again'));

    // Assert
    const client = field(dialog(), 'Application (client) ID');
    expect(errorOf(client)).toBe('This application is not registered in the tenant.');
    expect(document.activeElement).toBe(client);
  });

  it('paste_RefusedAndNoLongerValid_ShowsTheMessagesAndStartsAgain', async () => {
    // Arrange
    serverWith({ ...failure(), status: 'expired', reason: null });
    routes[`POST /api/connections/${fabrikamId}/authorization`] = { status: 200, body: { ...started, completion: 'pasteBack', redirectUri: 'http://localhost' } };
    const completeKey = `POST /api/connections/${fabrikamId}/authorization/complete`;
    routes[completeKey] = { status: 400, body: { title: 'The address is not a sign-in result.', reason: 'notAnAddress', detail: 'Paste the whole address, starting with http://localhost.' } };
    await renderAt(landing);
    await click(button(dialog(), 'Start the sign-in again'));
    const address = field(dialog(), 'Paste the address you were redirected to');

    // Act
    await click(button(dialog(), 'Complete'));
    const empty = errorOf(address);
    await type(address, 'not an address');
    await click(button(dialog(), 'Complete'));
    const refused = errorOf(address);
    routes[completeKey] = { status: 409, body: { title: 'This sign-in is no longer valid.', reason: 'noLongerValid' } };
    await type(address, 'http://localhost/?code=sample-code-1&state=sample-state-1');
    await click(button(dialog(), 'Complete'));
    const conflict = errorOf(address);
    await click(button(dialog(), 'Start the sign-in again'));

    // Assert
    expect(empty).toBe('Paste the whole address from the browser’s address bar.');
    expect(refused).toBe('Paste the whole address, starting with http://localhost.');
    expect(conflict).toBe('This sign-in is no longer valid.');
    expect(calls(completeKey)).toHaveLength(2);
    expect(calls(`POST /api/connections/${fabrikamId}/authorization`)).toHaveLength(2);
  });
});

describe('Re-authorize', () => {
  it('reauthorize_ConnectionNeedsIt_PrefillsTheDetailsButNotTheSecret', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [northwind] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
      [`POST /api/connections/${northwindId}/authorization`]: { status: 200, body: started },
    });
    const page = await renderAt('/connections');

    // Act
    await click(button(rowOf(page, 'Northwind Traders'), 'Re-authorize'));
    const box = dialog();
    const values = {
      label: field(box, 'Connection name').value,
      labelReadOnly: field(box, 'Connection name').readOnly,
      tenant: field(box, 'Directory (tenant) ID').value,
      client: field(box, 'Application (client) ID').value,
      secret: field(box, 'Client secret').value,
    };
    await submitDetails();

    // Assert
    expect(values).toEqual({ label: 'Northwind Traders', labelReadOnly: true, tenant: tenantId, client: clientId, secret: '' });
    expect(calls(`POST /api/connections/${northwindId}/authorization`)).toEqual([{ redirectChoice: 'public' }]);
    expect(dialog().textContent).toContain('Sign in again to Microsoft 365');
  });
});

describe('Re-authorize from a flow', () => {
  it('address_ReauthorizeWithFullDetail_OpensTheReauthorizationAndAsksForCalendarsRead', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [connection()] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
      [`POST /api/connections/${fabrikamId}/authorization`]: { status: 200, body: started },
    });

    // Act
    await renderAt(`/connections/${fabrikamId}?reauthorize=1&calendarDetail=full`);
    const opened = dialog().textContent;
    const sentBeforeTheClick = calls(`POST /api/connections/${fabrikamId}/authorization`).length;
    await submitDetails();

    // Assert
    expect(window.location.search).toBe('');
    expect(sentBeforeTheClick).toBe(0);
    expect(opened).toContain('This re-authorization asks for Calendars.Read');
    expect(calls(`POST /api/connections/${fabrikamId}/authorization`)).toEqual([{ redirectChoice: 'public', calendarDetail: 'full' }]);
  });

  it('reauthorize_FullDetailInUse_NamesTheFlows', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [connection()] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
      [`POST /api/connections/${fabrikamId}/authorization`]: {
        status: 409,
        body: { reason: 'fullDetailInUse', flows: [{ id: '00000000-0000-0000-0000-000000000041', name: 'Fabrikam mirror' }] },
      },
    });

    // Act
    await renderAt(`/connections/${fabrikamId}?reauthorize=1`);
    await submitDetails();

    // Assert
    expect(dialog().textContent).toContain('Flows mirror this connection with the detail level Full, which needs Calendars.Read: Fabrikam mirror. Change their detail level first.');
  });

  it.each(['basic', 'everything', ''])('address_CalendarDetail%s_IsIgnoredAndAsksForNothingMore', async (detail) => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [connection()] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
      [`POST /api/connections/${fabrikamId}/authorization`]: { status: 200, body: started },
    });

    // Act
    await renderAt(`/connections/${fabrikamId}?reauthorize=1&calendarDetail=${detail}`);
    const opened = dialog().textContent;
    await submitDetails();

    // Assert
    expect(window.location.search).toBe('');
    expect(opened).not.toContain('This re-authorization asks for Calendars.Read');
    expect(calls(`POST /api/connections/${fabrikamId}/authorization`)).toEqual([{ redirectChoice: 'public' }]);
  });

  it('address_ReauthorizeNotOne_OpensNothing', async () => {
    // Arrange
    Element.prototype.scrollIntoView = vi.fn();
    server({
      'GET /api/connections': { status: 200, body: { connections: [connection()] } },
      'GET /api/connections/setup/microsoft365': { status: 200, body: setup },
    });

    // Act
    await renderAt(`/connections/${fabrikamId}?reauthorize=yes&calendarDetail=full`);

    // Assert
    expect(window.location.search).toBe('');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(fetchMock.mock.calls.filter(([, init]) => (init as RequestInit | undefined)?.method === 'POST')).toEqual([]);
  });
});

describe('Small dialogs', () => {
  it('updateSecret_Saved_SendsOnceNeverPrefillsAndTheWarningGoes', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [contoso] } },
      [`PUT /api/connections/${contosoId}/secret`]: () => {
        routes['GET /api/connections'] = { status: 200, body: { connections: [{ ...contoso, warning: null, secretExpiresOn: '2027-12-31' }] } };
        return { status: 204 };
      },
    });
    const page = await renderAt('/connections');
    await click(button(rowOf(page, 'Contoso'), 'Update secret'));
    const secret = field(dialog(), 'New client secret');
    const prefilled = secret.value;

    // Act
    await type(secret, 'synthetic-secret-2');
    await type(field(dialog(), 'Secret expires on'), '2027-12-31');
    const save = button(dialog(), 'Save secret');
    await act(async () => {
      save.click();
      save.click();
    });
    await settle();

    // Assert
    expect(prefilled).toBe('');
    expect(secret.type).toBe('password');
    expect(calls(`PUT /api/connections/${contosoId}/secret`)).toEqual([{ secret: 'synthetic-secret-2', secretExpiresOn: '2027-12-31' }]);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.banner.warn')).toBeNull();
    expect(rowOf(page, 'Contoso').querySelector('.badge.ok')).not.toBeNull();
  });

  it('updateSecret_ClosedAndOpenedAgain_StartsEmpty', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [contoso] } } });
    const page = await renderAt('/connections');
    await click(button(rowOf(page, 'Contoso'), 'Update secret'));
    await type(field(dialog(), 'New client secret'), 'synthetic-secret-3');

    // Act
    await click(button(dialog(), 'Cancel'));
    await click(button(rowOf(page, 'Contoso'), 'Update secret'));

    // Assert
    expect(field(dialog(), 'New client secret').value).toBe('');
    expect(document.body.innerHTML).not.toContain('synthetic-secret-3');
  });

  it('updateSecret_RetryRefusedWithAFrameBeforeTheRender_FocusesTheSecretField', async () => {
    // Arrange
    const secretKey = `PUT /api/connections/${contosoId}/secret`;
    server({ 'GET /api/connections': { status: 200, body: { connections: [contoso] } }, [secretKey]: inactive });
    const page = await renderAt('/connections');
    await click(button(rowOf(page, 'Contoso'), 'Update secret'));
    await type(field(dialog(), 'New client secret'), 'synthetic-secret-2');
    await click(button(dialog(), 'Save secret'));
    routes[secretKey] = { status: 400, body: { title: 'One or more validation errors occurred.', errors: { secret: ['The secret is too short.'] } } };
    frameBeforeTheRender();

    // Act
    await click(button(dialog(), 'Try again'));

    // Assert
    const secret = field(dialog(), 'New client secret');
    expect(errorOf(secret)).toBe('The secret is too short.');
    expect(document.activeElement).toBe(secret);
  });

  it('rename_RetryRefusedWithAFrameBeforeTheRender_FocusesTheNameField', async () => {
    // Arrange
    const renameKey = `PATCH /api/connections/${fabrikamId}`;
    server({ 'GET /api/connections': { status: 200, body: { connections: [contoso, connection()] } }, [renameKey]: inactive });
    const page = await renderAt('/connections');
    await click(page.querySelector(`[aria-label="More actions for Fabrikam"]`) as HTMLElement);
    await click(button(page, 'Rename'));
    await type(field(dialog(), 'Connection name'), 'Contoso');
    await click(button(dialog(), 'Save name'));
    routes[renameKey] = { status: 409, body: { title: 'A connection named Contoso already exists.', existingConnectionId: contosoId, existingConnectionLabel: 'Contoso' } };
    frameBeforeTheRender();

    // Act
    await click(button(dialog(), 'Try again'));

    // Assert
    const name = field(dialog(), 'Connection name');
    expect(errorOf(name)).toBe('A connection named Contoso already exists.');
    expect(document.activeElement).toBe(name);
  });

  it('rename_DuplicateLabel_ShowsTheRefusalAtTheField', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [contoso, connection()] } },
      [`PATCH /api/connections/${fabrikamId}`]: { status: 409, body: { title: 'A connection named Contoso already exists.', existingConnectionId: contosoId, existingConnectionLabel: 'Contoso' } },
    });
    const page = await renderAt('/connections');
    await click(page.querySelector(`[aria-label="More actions for Fabrikam"]`) as HTMLElement);
    await click(button(page, 'Rename'));

    // Act
    await type(field(dialog(), 'Connection name'), 'Contoso');
    await click(button(dialog(), 'Save name'));

    // Assert
    expect(errorOf(field(dialog(), 'Connection name'))).toBe('A connection named Contoso already exists.');
  });

  it('remove_ConnectionAlreadyGone_ClosesReloadsAndSaysSo', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [connection()] } },
      [`DELETE /api/connections/${fabrikamId}`]: () => {
        routes['GET /api/connections'] = { status: 200, body: { connections: [] } };
        return { status: 404 };
      },
    });
    const page = await renderAt('/connections');
    await click(page.querySelector(`[aria-label="More actions for Fabrikam"]`) as HTMLElement);
    await click(button(page, 'Remove'));
    const cancelFocused = document.activeElement?.textContent;

    // Act
    await click(button(dialog(), 'Remove connection'));

    // Assert
    expect(cancelFocused).toBe('Cancel');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.textContent).toContain('That connection no longer exists. The list was reloaded.');
    expect(page.querySelector('.empty')).not.toBeNull();
  });

  it('remove_UsedByAFlow_ShowsTheServerTitle', async () => {
    // Arrange
    server({
      'GET /api/connections': { status: 200, body: { connections: [connection()] } },
      [`DELETE /api/connections/${fabrikamId}`]: { status: 409, body: { title: 'A flow uses this connection.' } },
    });
    const page = await renderAt('/connections');
    await click(page.querySelector(`[aria-label="More actions for Fabrikam"]`) as HTMLElement);
    await click(button(page, 'Remove'));

    // Act
    await click(button(dialog(), 'Remove connection'));

    // Assert
    expect(page.textContent).toContain('A flow uses this connection. The list was reloaded.');
    expect(rowOf(page, 'Fabrikam')).toBeDefined();
  });
});
