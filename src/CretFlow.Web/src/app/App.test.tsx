import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { setSystemPrefersDark } from '../test/setup';
import { App } from './App';
import { themeStorageKey } from './theme';

const owner = { userName: 'alex', displayName: 'Alex Example' };
let root: Root | undefined;
let container: HTMLElement | undefined;

function serverAnswers(session: { status: number; body?: unknown }) {
  const fetch = vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/api/session') {
      return new Response(session.body === undefined ? null : JSON.stringify(session.body), { status: session.status });
    }

    if (url === '/api/settings/public-url') {
      return Response.json({ publicUrl: 'https://cretflow.example.com/', redirectUri: 'https://cretflow.example.com/oauth/callback' });
    }

    return new Response(null, { status: 404 });
  });
  vi.stubGlobal('fetch', fetch);
  return fetch;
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

afterEach(() => {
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
    serverAnswers({ status: 200, body: owner });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect(currentNavLink(page)).toBe('Flows');
    expect(page.querySelector('.topbar strong')?.textContent).toBe('Flows');
    expect(page.querySelector('.empty h2')?.textContent).toBe('Nothing here yet');
    expect(page.querySelector('.avatar')?.textContent).toBe('AE');
    expect(page.querySelector('.foot-url')?.textContent).toBe('cretflow.example.com');
    expect(document.title).toBe('CretFlow · Flows');
  });

  it('render_SessionAtRoot_ShowsTheEmptyOverview', async () => {
    // Arrange
    serverAnswers({ status: 200, body: owner });

    // Act
    const page = await renderAt('/');

    // Assert
    expect(currentNavLink(page)).toBe('Overview');
    expect(page.querySelector('h1')?.textContent).toBe('Overview');
    expect(page.querySelectorAll('.stat')).toHaveLength(4);
    expect(page.querySelector('.empty h2')?.textContent).toBe('No flows yet');
  });

  it('clickNavLink_Connections_ChangesScreenWithoutReloading', async () => {
    // Arrange
    const fetch = serverAnswers({ status: 200, body: owner });
    const page = await renderAt('/');
    const callsBefore = fetch.mock.calls.length;

    // Act
    await click(page.querySelector('.nav a[href="/connections"]'));

    // Assert
    expect(window.location.pathname).toBe('/connections');
    expect(currentNavLink(page)).toBe('Connections');
    expect(fetch.mock.calls.length).toBe(callsBefore);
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
    const fetch = serverAnswers({ status: 401 });
    const page = await renderAt('/');
    (page.querySelector('#sign-in-user') as HTMLInputElement).value = 'alex';
    (page.querySelector('#sign-in-password') as HTMLInputElement).value = 'not-the-password';

    // Act
    await act(async () => page.querySelector('form')?.requestSubmit());

    // Assert
    expect(fetch).toHaveBeenCalledWith('/api/session', expect.objectContaining({ method: 'POST' }));
    expect(page.querySelector('[role="alert"]')?.textContent).toBe('The user name or the password is not correct.');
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
});
