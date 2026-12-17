import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { setSystemPrefersDark } from '../test/setup';
import { App } from './App';
import { themeStorageKey } from './theme';

const owner = { userName: 'alex', displayName: 'Alex Example' };
let root: Root | undefined;
let container: HTMLElement | undefined;

type Answer = { status: number; body?: unknown };
type Route = Answer | ((init: RequestInit | undefined) => Answer);

// Answers per "METHOD /path"; the public URL is always known, everything else is 404.
function server(routes: Record<string, Route>) {
  const fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const key = `${init?.method ?? 'GET'} ${String(input)}`;
    if (key === 'GET /api/settings/public-url') {
      return Response.json({ publicUrl: 'https://cretflow.example.com/', redirectUri: 'https://cretflow.example.com/oauth/callback' });
    }

    const route = routes[key];
    const answer = typeof route === 'function' ? route(init) : (route ?? { status: 404 });
    return new Response(answer.body === undefined ? null : JSON.stringify(answer.body), { status: answer.status });
  });
  vi.stubGlobal('fetch', fetch);
  return fetch;
}

function serverAnswers(session: Answer) {
  return server({ 'GET /api/session': session });
}

function headersOf(fetch: ReturnType<typeof server>, key: string): Record<string, string> | undefined {
  const call = fetch.mock.calls.find(([input, init]) => `${init?.method ?? 'GET'} ${String(input)}` === key);
  return call?.[1]?.headers as Record<string, string> | undefined;
}

async function type(page: HTMLElement, selector: string, value: string) {
  const input = page.querySelector(selector) as HTMLInputElement;
  const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
  await act(async () => {
    setValue?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

async function submit(page: HTMLElement) {
  await act(async () => page.querySelector('form')?.requestSubmit());
}

async function renderAt(pathname: string): Promise<HTMLElement> {
  window.history.replaceState(null, '', pathname);
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
  await act(async () => root?.render(<App />));
  return container;
}

async function click(element: Element | null | undefined) {
  await act(async () => (element as HTMLElement).dispatchEvent(new MouseEvent('click', { bubbles: true, button: 0 })));
}

function currentNavLink(page: HTMLElement): string | undefined {
  return page.querySelector('.nav a[aria-current="page"]')?.textContent ?? undefined;
}

const flowId = '00000000-0000-0000-0000-000000000041';
const otherFlowId = '00000000-0000-0000-0000-000000000042';
const thirdFlowId = '00000000-0000-0000-0000-000000000043';
const fourthFlowId = '00000000-0000-0000-0000-000000000044';

// One line of GET /api/flows.
function flowLine(overrides: Record<string, unknown> = {}) {
  return {
    id: flowId,
    name: 'Contoso to Clients',
    state: 'active',
    pauseReason: null,
    pausedAt: null,
    sourceConnectionId: '00000000-0000-0000-0000-000000000011',
    sourceConnectionLabel: 'Contoso',
    targetConnectionId: '00000000-0000-0000-0000-000000000021',
    targetConnectionLabel: 'Personal Google',
    targetCalendarName: 'Clients',
    lastRunAt: '2026-12-10T09:58:00Z',
    lastSuccessAt: '2026-12-10T09:58:00Z',
    lastChangeAt: '2026-12-10T09:40:00Z',
    mirroredCount: 184,
    unansweredCount: 2,
    late: false,
    lastRebaselineAt: '2026-12-10T03:00:00Z',
    running: false,
    progress: null,
    ...overrides,
  };
}

async function settle() {
  for (let round = 0; round < 6; round++) {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
  }
}

const attentionItem = {
  id: '00000000-0000-0000-0000-000000000021',
  kind: 'connection.reauthorizationRequired',
  subject: { kind: 'connection', id: '00000000-0000-0000-0000-000000000011', label: 'Contoso' },
  firstSeenAt: '2026-12-10T09:00:00Z',
  lastSeenAt: '2026-12-10T10:30:00Z',
  resolvedAt: null,
  details: {
    reason: 'grantRejected',
    providerCode: 'AADSTS700082',
    providerError: 'invalid_grant',
    stage: 'refresh',
    scope: null,
    testingHint: false,
    secretExpiresOn: null,
  },
  explanation: { text: 'The authorization expired or was revoked.', action: 'Re-authorize the connection.', guideSection: 'reauthorize' },
  action: { kind: 'reauthorize', connectionId: '00000000-0000-0000-0000-000000000011' },
};

afterEach(() => {
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT';
  act(() => root?.unmount());
  container?.remove();
  root = undefined;
});

describe('App', () => {
  it.each(['/', '/flows', '/settings/account'])('render_NoSessionAt%s_ShowsOnlyTheSignInScreen', async (pathname) => {
    // Arrange
    serverAnswers({ status: 401 });

    // Act
    const page = await renderAt(pathname);

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Sign in');
    expect(page.querySelector('.sidebar')).toBeNull();
  });

  it('render_SessionAtDeepRoute_ShowsTheShellOnThatScreen', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner }, 'GET /api/runs?limit=50': { status: 200, body: { entries: [], next: null } } });

    // Act
    const page = await renderAt('/activity');
    await settle();

    // Assert
    expect(currentNavLink(page)).toBe('Activity');
    expect(page.querySelector('.topbar strong')?.textContent).toBe('Activity');
    expect(page.querySelector('.empty h2')?.textContent).toBe('Nothing has run yet.');
    expect(page.querySelector('.avatar')?.textContent).toBe('AE');
    expect(page.querySelector('.foot-url')?.textContent).toBe('cretflow.example.com');
    expect(document.title).toBe('CretFlow · Activity');
  });

  // S-056: the not-found screen says its heading and its text once, not in the page head and again in its card.
  it('render_UnknownAddress_ShowsTheNotFoundHeadingAndTextOnce', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner } });

    // Act
    const page = await renderAt('/no-such-page');
    await settle();
    const main = page.querySelector('.page') ?? page;

    // Assert
    expect([...main.querySelectorAll('h1, h2')].map((heading) => heading.textContent)).toEqual(['Page not found']);
    expect(main.querySelector('h1')?.textContent).toBe('Page not found');
    expect(main.textContent?.split('There is no page at this address.')).toHaveLength(2);
    expect(main.querySelector<HTMLAnchorElement>('a.btn')?.getAttribute('href')).toBe('/');
  });

  it('render_SessionAtRootWithoutFlows_ShowsTheEmptyOverview', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner }, 'GET /api/flows': { status: 200, body: { flows: [] } } });

    // Act
    const page = await renderAt('/');
    await settle();

    // Assert
    expect(currentNavLink(page)).toBe('Overview');
    expect(page.querySelector('h1')?.textContent).toBe('Overview');
    expect(page.querySelectorAll('.stat')).toHaveLength(4);
    expect(page.querySelector('.empty h2')?.textContent).toBe('Mirror your first calendar');
    expect(page.querySelector('.empty a[href="/flows/new"]')?.textContent).toBe('New flow');
    expect(page.querySelector('.health')?.textContent).toBe('No flows yet');
  });

  it('render_OverviewWithFlows_ShowsTheirCardsAndSaysNothingOfNoFlows', async () => {
    // Arrange
    server({
      'GET /api/session': { status: 200, body: owner },
      'GET /api/flows': { status: 200, body: { flows: [flowLine(), flowLine({ id: otherFlowId, name: 'Fabrikam to Clients', state: 'paused', pauseReason: 'removalsHeld' })] } },
    });

    // Act
    const page = await renderAt('/');
    await settle();

    // Assert
    expect(page.textContent).not.toContain('No flows yet');
    expect(page.textContent).not.toContain('nothing has run');
    const cards = [...page.querySelectorAll<HTMLAnchorElement>('main a.flow-card')];
    expect(cards.map((card) => card.getAttribute('href'))).toEqual([`/flows/${flowId}`, `/flows/${otherFlowId}`]);
    expect(cards.map((card) => card.querySelector('.badge')?.textContent)).toEqual(['Healthy', 'Paused: waiting for confirmation']);
    expect(page.querySelector('main .section-head .muted')?.textContent).toBe('2 flows');
    expect(page.querySelector('main .section-head a')?.getAttribute('href')).toBe('/flows');
  });

  it('render_TopBarWithFlows_SaysWhatTheListSupports', async () => {
    // Arrange
    server({
      'GET /api/session': { status: 200, body: owner },
      'GET /api/flows': {
        status: 200,
        body: {
          flows: [
            flowLine(),
            flowLine({ id: otherFlowId, state: 'paused', pauseReason: 'googleQuota' }),
            flowLine({ id: thirdFlowId, late: true }),
            flowLine({ id: fourthFlowId, state: 'disabled' }),
          ],
        },
      },
    });

    // Act
    const page = await renderAt('/connections');
    await settle();

    // Assert
    expect([...page.querySelectorAll('.health .health-part')].map((part) => part.textContent)).toEqual(['2 flows need attention', '1 healthy', '1 disabled']);
  });

  it('render_TopBarFlowsUnreadable_MakesNoClaim', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner }, 'GET /api/flows': { status: 500 } });

    // Act
    const page = await renderAt('/settings');
    await settle();

    // Assert
    expect(page.querySelector('.health')).toBeNull();
  });

  it('render_TopBarFlowCreated_ReadsTheFlowsAgain', async () => {
    // Arrange
    let flows: unknown[] = [];
    server({ 'GET /api/session': { status: 200, body: owner }, 'GET /api/flows': () => ({ status: 200, body: { flows } }) });
    const page = await renderAt('/settings');
    await settle();
    expect(page.querySelector('.health')?.textContent).toBe('No flows yet');
    flows = [flowLine({ state: 'disabled' })];

    // Act
    await act(async () => window.dispatchEvent(new Event('cretflow:flows-changed')));
    await settle();

    // Assert
    expect(page.querySelector('.health')?.textContent).toBe('1 disabled');
  });

  it('render_OpenAttentionItems_ListsThemOnTheOverviewWithCodeAndTimesAndCountsThemOnOverview', async () => {
    // Arrange
    server({
      'GET /api/session': { status: 200, body: owner },
      'GET /api/attention?state=open': { status: 200, body: { items: [attentionItem] } },
      'GET /api/flows': { status: 200, body: { flows: [] } },
    });

    // Act
    const page = await renderAt('/');
    await settle();

    // Assert
    const items = page.querySelectorAll('.attention-item');
    expect(items).toHaveLength(1);
    const item = items[0];
    expect(item.querySelector('.attention-title')?.textContent).toBe('Contoso needs re-authorization');
    expect(item.querySelector('.attention-subject')?.getAttribute('href')).toBe('/connections/00000000-0000-0000-0000-000000000011');
    const body = [...item.querySelectorAll('.attention-body')].map((paragraph) => paragraph.textContent);
    expect(body[0]).toContain('The provider refused the authorization.');
    expect(body).toContain('The authorization expired or was revoked.');
    expect(item.querySelector('code')?.textContent).toBe('AADSTS700082');
    expect([...item.querySelectorAll('time')].map((time) => time.getAttribute('datetime'))).toEqual(['2026-12-10T09:00:00Z', '2026-12-10T10:30:00Z']);
    expect(item.querySelector('a.btn')?.getAttribute('href')).toBe('/connections/00000000-0000-0000-0000-000000000011?reauthorize=1');
    expect(page.querySelector('.attention .section-head .muted')?.textContent).toBe('1 open');
    expect(page.querySelector('.nav a[href="/"] .nav-count')?.textContent).toBe('1');
    expect(page.querySelector('.nav a[href="/connections"] .nav-count')).toBeNull();
    expect(page.querySelectorAll('.stat')).toHaveLength(4);
  });

  it('render_NoOpenAttentionItems_ShowsNoListAndNoCount', async () => {
    // Arrange
    server({
      'GET /api/session': { status: 200, body: owner },
      'GET /api/attention?state=open': { status: 200, body: { items: [] } },
    });

    // Act
    const page = await renderAt('/');

    // Assert
    expect(page.querySelector('.attention')).toBeNull();
    expect(page.querySelector('.nav-count')).toBeNull();
    expect(page.querySelector('h1')?.textContent).toBe('Overview');
  });

  it('clickNavLink_Connections_ChangesScreenWithoutReloading', async () => {
    // Arrange
    const fetch = serverAnswers({ status: 200, body: owner });
    const page = await renderAt('/');
    const sessionChecks = () => fetch.mock.calls.filter(([input]) => String(input) === '/api/session').length;
    const checksBefore = sessionChecks();

    // Act
    await click(page.querySelector('.nav a[href="/connections"]'));

    // Assert: the connections screen asks for its own data; the session is not checked again, as on a reload.
    expect(window.location.pathname).toBe('/connections');
    expect(currentNavLink(page)).toBe('Connections');
    expect(sessionChecks()).toBe(checksBefore);
  });

  it('render_ServerUnreachable_OffersToTryAgain', async () => {
    // Arrange
    vi.stubGlobal('fetch', vi.fn(async () => Promise.reject(new TypeError('Failed to fetch'))));

    // Act
    const page = await renderAt('/');

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('CretFlow cannot be reached');
  });

  it('submitSignIn_ServerRejects_ShowsTheReason', async () => {
    // Arrange
    const fetch = server({ 'GET /api/session': { status: 401 }, 'POST /api/session': { status: 401 } });
    const page = await renderAt('/');
    (page.querySelector('#sign-in-user') as HTMLInputElement).value = 'alex';
    (page.querySelector('#sign-in-password') as HTMLInputElement).value = 'not-the-password';

    // Act
    await act(async () => page.querySelector('form')?.requestSubmit());

    // Assert
    expect(fetch).toHaveBeenCalledWith('/api/session', expect.objectContaining({ method: 'POST' }));
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('The user name or the password is not correct.');
  });

  it('render_NoSessionAndNoOwner_ShowsTheFirstStartScreen', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 401 }, 'GET /api/setup': { status: 204 } });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Create the owner account');
    expect(page.querySelector('h1 + p')?.textContent).toBe(
      'This instance has no owner yet. CretFlow holds access to the accounts you connect, so only the person who runs it can create the owner: enter the setup code first.',
    );
    expect(page.querySelector('.badge')?.textContent).toBe('First start');
    expect(page.querySelector('.sidebar')).toBeNull();
  });

  it('submitSetup_PasswordShorterThanTwelve_ShowsTheRuleAndCreatesNothing', async () => {
    // Arrange
    const fetch = server({ 'GET /api/session': { status: 401 }, 'GET /api/setup': { status: 204 } });
    const page = await renderAt('/');
    await type(page, '#setup-code', 'K7QF-2MXP-9RTD-4HWN');
    await type(page, '#setup-name', 'Alex Example');
    await type(page, '#setup-user', 'alex@example.com');
    await type(page, '#setup-password', 'elevenchars');
    await type(page, '#setup-repeat', 'elevenchars');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('The password needs at least 12 characters.');
    expect(page.querySelector('.reqs li')?.className).not.toBe('ok');
    expect(fetch).not.toHaveBeenCalledWith('/api/setup', expect.objectContaining({ method: 'POST' }));
  });

  it('submitSetup_ValidOwner_SendsTheTokenAndOpensTheOverview', async () => {
    // Arrange
    let created = false;
    document.cookie = 'XSRF-TOKEN=example-token';
    const fetch = server({
      'GET /api/session': () => (created ? { status: 200, body: owner } : { status: 401 }),
      'GET /api/setup': () => ({ status: created ? 404 : 204 }),
      'POST /api/setup': () => {
        created = true;
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    await type(page, '#setup-code', 'K7QF-2MXP-9RTD-4HWN');
    await type(page, '#setup-name', 'Alex Example');
    await type(page, '#setup-user', 'alex@example.com');
    await type(page, '#setup-password', 'example-password-1');
    await type(page, '#setup-repeat', 'example-password-1');

    // Act
    await submit(page);

    // Assert
    expect(headersOf(fetch, 'POST /api/setup')?.['X-XSRF-TOKEN']).toBe('example-token');
    const call = fetch.mock.calls.find(([input, init]) => String(input) === '/api/setup' && init?.method === 'POST');
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({
      setupCode: 'K7QF-2MXP-9RTD-4HWN',
      displayName: 'Alex Example',
      userName: 'alex@example.com',
      password: 'example-password-1',
    });
    expect(page.querySelector('h1')?.textContent).toBe('Overview');
  });

  it('render_NoSessionAndNoOwner_AsksForTheSetupCodeFirstAndSaysWhereToFindIt', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 401 }, 'GET /api/setup': { status: 204 } });

    // Act
    const page = await renderAt('/');

    // Assert
    const fields = [...page.querySelectorAll('form input')].map((input) => input.id);
    expect(fields[0]).toBe('setup-code');
    expect(page.querySelector('label[for="setup-code"]')?.textContent).toBe('Setup code');
    expect(page.querySelector('#setup-code-hint')?.textContent).toBe(
      'CretFlow writes a new setup code to its container log at every start until the owner exists. Find it with docker logs cretflow.',
    );
    expect(page.querySelector('#setup-code-hint code')?.textContent).toBe('docker logs cretflow');
    expect(page.querySelector('#setup-code')?.getAttribute('aria-invalid')).toBeNull();
  });

  it('submitSetup_WrongSetupCode_ShowsTheMessageAtTheCodeField', async () => {
    // Arrange
    server({
      'GET /api/session': { status: 401 },
      'GET /api/setup': { status: 204 },
      'POST /api/setup': { status: 400, body: { errors: { setupCode: ['The setup code is not correct.'] } } },
    });
    const page = await renderAt('/');
    await type(page, '#setup-code', 'K7QF-2MXP-9RTD-4HVN');
    await type(page, '#setup-name', 'Alex Example');
    await type(page, '#setup-user', 'alex@example.com');
    await type(page, '#setup-password', 'example-password-1');
    await type(page, '#setup-repeat', 'example-password-1');

    // Act
    await submit(page);

    // Assert
    const code = page.querySelector('#setup-code');
    expect(code?.getAttribute('aria-invalid')).toBe('true');
    expect(code?.getAttribute('aria-describedby')).toBe('setup-code-error setup-code-hint');
    expect(page.querySelector('#setup-code-error')?.textContent).toBe(
      'This setup code is not valid. Copy it again from the container log; a restart creates a new code.',
    );
    expect(page.querySelectorAll('[role="alert"]')).toHaveLength(1);
    expect(document.activeElement).toBe(code);
    expect(page.querySelector('h1')?.textContent).toBe('Create the owner account');
  });

  it('submitSetup_TooManyRequests_AsksToWait', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 401 }, 'GET /api/setup': { status: 204 }, 'POST /api/setup': { status: 429 } });
    const page = await renderAt('/');
    await type(page, '#setup-code', 'K7QF-2MXP-9RTD-4HWN');
    await type(page, '#setup-name', 'Alex Example');
    await type(page, '#setup-user', 'alex@example.com');
    await type(page, '#setup-password', 'example-password-1');
    await type(page, '#setup-repeat', 'example-password-1');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('Too many attempts. Wait a minute, then try again.');
    expect(page.querySelector('#setup-code')?.getAttribute('aria-invalid')).toBeNull();
  });

  it('submitSetup_PasswordsDiffer_SaysSoAndCreatesNothing', async () => {
    // Arrange
    const fetch = server({ 'GET /api/session': { status: 401 }, 'GET /api/setup': { status: 204 } });
    const page = await renderAt('/');
    await type(page, '#setup-code', 'K7QF-2MXP-9RTD-4HWN');
    await type(page, '#setup-name', 'Alex Example');
    await type(page, '#setup-user', 'alex@example.com');
    await type(page, '#setup-password', 'example-password-1');
    await type(page, '#setup-repeat', 'example-password-2');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('The two passwords are not the same.');
    expect(fetch).not.toHaveBeenCalledWith('/api/setup', expect.objectContaining({ method: 'POST' }));
  });

  it('submitSignIn_AccountLocked_SaysWhenToTryAgain', async () => {
    // Arrange
    const until = new Date(2026, 11, 9, 14, 35);
    server({ 'GET /api/session': { status: 401 }, 'POST /api/session': { status: 423, body: { lockedUntil: until.toISOString() } } });
    const page = await renderAt('/');
    await type(page, '#sign-in-user', 'alex@example.com');
    await type(page, '#sign-in-password', 'example-password-1');

    // Act
    await submit(page);

    // Assert
    const time = until.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    expect(page.querySelector('[role="alert"]')?.textContent).toBe(`Too many failed attempts. Try again after ${time}.`);
  });

  it('submitSignIn_TooManyRequests_AsksToWait', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 401 }, 'POST /api/session': { status: 429 } });
    const page = await renderAt('/');
    await type(page, '#sign-in-user', 'alex@example.com');
    await type(page, '#sign-in-password', 'example-password-1');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('Too many sign-in attempts. Wait a minute, then try again.');
  });

  it('submitSignIn_KeepSignedInUnticked_AsksForASessionThatEndsWithTheBrowser', async () => {
    // Arrange
    const fetch = server({ 'GET /api/session': { status: 401 }, 'POST /api/session': { status: 401 } });
    const page = await renderAt('/');
    await type(page, '#sign-in-user', 'alex@example.com');
    await type(page, '#sign-in-password', 'example-password-1');
    await click(page.querySelector('input[name="keepSignedIn"]'));

    // Act
    await submit(page);

    // Assert
    const call = fetch.mock.calls.find(([input, init]) => String(input) === '/api/session' && init?.method === 'POST');
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({ userName: 'alex@example.com', password: 'example-password-1', keepSignedIn: false });
  });

  it('signOutInOwnerMenu_SignedIn_EndsTheSessionAndShowsSignIn', async () => {
    // Arrange
    let signedIn = true;
    document.cookie = 'XSRF-TOKEN=example-token';
    const fetch = server({
      'GET /api/session': () => (signedIn ? { status: 200, body: owner } : { status: 401 }),
      'DELETE /api/session': () => {
        signedIn = false;
        return { status: 204 };
      },
    });
    const page = await renderAt('/flows');
    await click(page.querySelector('.avatar'));
    const signOut = [...page.querySelectorAll('.menu button')].find((button) => button.textContent === 'Sign out');

    // Act
    await click(signOut);

    // Assert
    expect(headersOf(fetch, 'DELETE /api/session')?.['X-XSRF-TOKEN']).toBe('example-token');
    expect(page.querySelector('h1')?.textContent).toBe('Sign in');
    expect(window.location.pathname).toBe('/');
  });

  it('clickChangePasswordInOwnerMenu_SignedIn_OpensTheAccountScreen', async () => {
    // Arrange
    serverAnswers({ status: 200, body: owner });
    const page = await renderAt('/');
    await click(page.querySelector('.avatar'));

    // Act
    await click(page.querySelector('.menu a[href="/settings/account"]'));

    // Assert
    expect(window.location.pathname).toBe('/settings/account');
    expect(page.querySelector('h1')?.textContent).toBe('Account');
    expect(currentNavLink(page)).toBe('Settings');
    expect(page.querySelector('.kv dd')?.textContent).toBe('Alex Example');
  });

  it('submitChangePassword_Accepted_ConfirmsAndClearsTheForm', async () => {
    // Arrange
    const fetch = server({ 'GET /api/session': { status: 200, body: owner }, 'PUT /api/session/password': { status: 204 } });
    const page = await renderAt('/settings/account');
    await type(page, '#account-current', 'example-password-1');
    await type(page, '#account-new', 'example-password-2');
    await type(page, '#account-repeat', 'example-password-2');

    // Act
    await submit(page);

    // Assert
    const call = fetch.mock.calls.find(([input]) => String(input) === '/api/session/password');
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({ currentPassword: 'example-password-1', newPassword: 'example-password-2' });
    expect(page.querySelector('[role="status"]')?.textContent).toBe('The password was changed. Other browsers are signed out.');
    expect((page.querySelector('#account-new') as HTMLInputElement).value).toBe('');
  });

  it('submitChangePassword_WrongCurrentPassword_SaysSo', async () => {
    // Arrange
    server({
      'GET /api/session': { status: 200, body: owner },
      'PUT /api/session/password': { status: 400, body: { errors: { currentPassword: ['The current password is not correct.'] } } },
    });
    const page = await renderAt('/settings/account');
    await type(page, '#account-current', 'not-the-password');
    await type(page, '#account-new', 'example-password-2');
    await type(page, '#account-repeat', 'example-password-2');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('The current password is not correct.');
  });

  it('submitChangePassword_AccountLocked_SaysUntilWhen', async () => {
    // Arrange
    const until = new Date(2026, 11, 9, 14, 35);
    server({
      'GET /api/session': { status: 200, body: owner },
      'PUT /api/session/password': { status: 423, body: { lockedUntil: until.toISOString() } },
    });
    const page = await renderAt('/settings/account');
    await type(page, '#account-current', 'not-the-password');
    await type(page, '#account-new', 'example-password-2');
    await type(page, '#account-repeat', 'example-password-2');

    // Act
    await submit(page);

    // Assert
    const time = until.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    expect(page.querySelector('[role="alert"]')?.textContent).toBe(`Too many wrong passwords. The account is locked until ${time}.`);
  });

  it('submitChangePassword_TooManyRequests_AsksToWait', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner }, 'PUT /api/session/password': { status: 429 } });
    const page = await renderAt('/settings/account');
    await type(page, '#account-current', 'not-the-password');
    await type(page, '#account-new', 'example-password-2');
    await type(page, '#account-repeat', 'example-password-2');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('Too many attempts. Wait a minute, then try again.');
  });

  it('submitChangePassword_SessionEndedElsewhere_ShowsSignIn', async () => {
    // Arrange
    let signedIn = true;
    server({
      'GET /api/session': () => (signedIn ? { status: 200, body: owner } : { status: 401 }),
      'PUT /api/session/password': () => {
        signedIn = false;
        return { status: 401 };
      },
    });
    const page = await renderAt('/settings/account');
    await type(page, '#account-current', 'example-password-1');
    await type(page, '#account-new', 'example-password-2');
    await type(page, '#account-repeat', 'example-password-2');

    // Act
    await submit(page);

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Sign in');
  });

  it('render_NoChoiceAndSystemDark_LeavesTheThemeToTheSystem', async () => {
    // Arrange
    setSystemPrefersDark(true);
    serverAnswers({ status: 200, body: owner });

    // Act
    const page = await renderAt('/');

    // Assert
    expect(document.documentElement.dataset.theme).toBeUndefined();
    expect(page.querySelector('.topbar .btn.icon')?.getAttribute('aria-label')).toBe('Switch to light theme');
  });

  it('chooseThemeInOwnerMenu_Dark_AppliesAndRemembersIt', async () => {
    // Arrange
    serverAnswers({ status: 200, body: owner });
    const page = await renderAt('/');
    await click(page.querySelector('.avatar'));
    const dark = [...page.querySelectorAll('.menu .segmented button')].find((button) => button.textContent?.includes('Dark'));

    // Act
    await click(dark);

    // Assert
    expect(document.documentElement.dataset.theme).toBe('dark');
    expect(window.localStorage.getItem(themeStorageKey)).toBe('dark');
    expect(dark?.getAttribute('aria-pressed')).toBe('true');
  });

  it('chooseThemeInOwnerMenu_Auto_ForgetsTheChoice', async () => {
    // Arrange
    window.localStorage.setItem(themeStorageKey, 'light');
    document.documentElement.dataset.theme = 'light';
    serverAnswers({ status: 200, body: owner });
    const page = await renderAt('/');
    await click(page.querySelector('.avatar'));
    const auto = [...page.querySelectorAll('.menu .segmented button')].find((button) => button.textContent?.includes('Auto'));

    // Act
    await click(auto);

    // Assert
    expect(document.documentElement.dataset.theme).toBeUndefined();
    expect(window.localStorage.getItem(themeStorageKey)).toBeNull();
  });

  it('render_SettingsSignedIn_ShowsTheServerVersion', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner }, 'GET /api/settings/version': { status: 200, body: { version: '0.1.0' } } });

    // Act
    const page = await renderAt('/settings');

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Settings');
    expect(page.querySelector('.kv dt')?.textContent).toBe('Version');
    expect(page.querySelector('.kv dd')?.textContent).toBe('0.1.0');
  });

  it('render_SettingsVersionUnavailable_SaysItIsNotKnown', async () => {
    // Arrange
    server({ 'GET /api/session': { status: 200, body: owner }, 'GET /api/settings/version': { status: 500 } });

    // Act
    const page = await renderAt('/settings');

    // Assert
    expect(page.querySelector('.kv dd')?.textContent).toBe('Not known');
  });
});
