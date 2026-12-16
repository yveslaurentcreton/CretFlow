import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import backupPage from '../../../../docs/backup-and-restore.md?raw';
import { App } from '../app/App';
import { formatMoment } from '../messages/format';

// The Backups section of the Settings page against a fake API: fetch is replaced and answers per "METHOD /path", as in
// the other screens' tests. A route may answer later, so a test can look at the page while a backup is being written.

type Answer = { status: number; body?: unknown };
type Route = Answer | (() => Answer | Promise<Answer>);

const owner = { userName: 'alex@example.com', displayName: 'Alex Example' };
const backups = 'POST /api/settings/backups';
const written = { fileName: 'cretflow-manual-20261216T091902301Z.db', createdAt: '2026-12-16T09:19:02.301Z' };
const signedIn: Record<string, Route> = {
  'GET /api/session': { status: 200, body: owner },
  'GET /api/settings/version': { status: 200, body: { version: '0.1.0' } },
};

let root: Root | undefined;
let container: HTMLElement | undefined;

// Every answer the fake API gave, with the request it answered, so that a test can ask what the page did with it.
let answers: { key: string; response: Response }[] = [];

function server(routes: Record<string, Route>) {
  const fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const key = `${init?.method ?? 'GET'} ${String(input)}`;
    const route = routes[key];
    const answer = typeof route === 'function' ? await route() : (route ?? { status: 404 });
    const response = new Response(answer.body === undefined ? null : JSON.stringify(answer.body), { status: answer.status });
    answers.push({ key, response });
    return response;
  });
  vi.stubGlobal('fetch', fetch);
  return fetch;
}

function requests(fetch: ReturnType<typeof server>, key: string) {
  return fetch.mock.calls.filter(([input, init]) => `${init?.method ?? 'GET'} ${String(input)}` === key).map(([, init]) => init);
}

// An answer the test gives when it chooses to, so the request stays under way until then.
function later() {
  let give: (answer: Answer) => void = () => {};
  const answer = new Promise<Answer>((resolve) => {
    give = resolve;
  });
  return { route: () => answer, give };
}

async function settle() {
  for (let round = 0; round < 6; round++) {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
  }
}

async function renderSettings(): Promise<HTMLElement> {
  window.history.replaceState(null, '', '/settings');
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
  await act(async () => root?.render(<App />));
  await settle();
  return container;
}

async function click(element: Element) {
  await act(async () => (element as HTMLElement).dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 })));
  await settle();
}

function section(page: HTMLElement): HTMLElement {
  const backupsSection = [...page.querySelectorAll<HTMLElement>('section')].find((candidate) => candidate.querySelector('h2')?.textContent === 'Backups');
  if (backupsSection === undefined) {
    throw new Error('The Settings page has no section "Backups".');
  }

  return backupsSection;
}

function action(page: HTMLElement): HTMLButtonElement {
  const button = [...section(page).querySelectorAll<HTMLButtonElement>('button')].find((candidate) => candidate.textContent === 'Back up now');
  if (button === undefined) {
    throw new Error('The section "Backups" has no action "Back up now".');
  }

  return button;
}

const status = (page: HTMLElement) => section(page).querySelector<HTMLElement>('[role="status"]');
const alert = (page: HTMLElement) => section(page).querySelector<HTMLElement>('[role="alert"]');

beforeEach(() => {
  answers = [];
  vi.setSystemTime(new Date('2026-12-16T09:20:00Z'));
  document.cookie = 'XSRF-TOKEN=example-token';
});

afterEach(() => {
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT';
  act(() => root?.unmount());
  container?.remove();
  root = undefined;
  vi.useRealTimers();
});

describe('Settings, Backups', () => {
  it('render_SignedIn_SaysWhereBackupsAreKeptHowManyAndLinksToTheGuideOfTheRunningVersion', async () => {
    // Arrange
    server(signedIn);

    // Act
    const page = await renderSettings();

    // Assert
    const backupsSection = section(page);
    expect(backupsSection.getAttribute('aria-labelledby')).toBe(backupsSection.querySelector('h2')?.id);
    expect(backupsSection.querySelector('.set-value')?.textContent).toBe(
      'The directory backups in the data directory: /data/backups in the container, unless CRETFLOW_DATA_DIR names another one.',
    );
    expect([...backupsSection.querySelectorAll('.set-value code')].map((code) => code.textContent)).toEqual(['backups', '/data/backups', 'CRETFLOW_DATA_DIR']);
    expect(backupsSection.textContent).toContain('On the same disk as the database, so copy your backups off the machine as well.');
    expect(backupsSection.textContent).toContain('CretFlow keeps the seven newest backups made here and removes older ones.');
    const guide = backupsSection.querySelector('a');
    expect(guide?.textContent).toBe('Backup and restore');
    expect(guide?.getAttribute('href')).toBe('https://github.com/yveslaurentcreton/CretFlow/blob/v0.1.0/docs/backup-and-restore.md');
    expect(guide?.getAttribute('target')).toBe('_blank');
    expect(guide?.getAttribute('rel')).toBe('noopener noreferrer');
    expect(backupPage.split(/\r?\n/)[0]).toBe(`# ${guide?.textContent}`);
    expect(status(page)?.textContent).toBe('');
    expect(alert(page)).toBeNull();
  });

  it('backUpNow_WhileTheBackupIsWritten_CannotBeChosenAgainAndSendsOneRequest', async () => {
    // Arrange
    const answer = later();
    const fetch = server({ ...signedIn, [backups]: answer.route });
    const page = await renderSettings();
    const button = action(page);
    button.focus();

    // Act
    await click(button);
    const whileWriting = { disabled: button.getAttribute('aria-disabled'), said: status(page)?.textContent, focused: document.activeElement === button };
    await click(button);
    await click(button);

    // Assert
    expect(whileWriting).toEqual({ disabled: 'true', said: 'Writing the backup…', focused: true });
    expect(button.disabled).toBe(false);
    const sent = requests(fetch, backups);
    expect(sent).toHaveLength(1);
    expect((sent[0]?.headers as Record<string, string>)['X-XSRF-TOKEN']).toBe('example-token');
    expect(sent[0]?.body).toBeUndefined();
    answer.give({ status: 200, body: written });
    await settle();
    expect(button.getAttribute('aria-disabled')).toBe('false');
    expect(requests(fetch, backups)).toHaveLength(1);
  });

  it('backUpNow_Written_NamesTheFileAndTheTimeOfTheAnswerInTheStatusRegion', async () => {
    // Arrange
    server({ ...signedIn, [backups]: { status: 200, body: written } });
    const page = await renderSettings();
    const button = action(page);
    const region = status(page);
    button.focus();

    // Act
    await click(button);

    // Assert: the region that was on the page before the backup now holds the result, so it is announced.
    expect(status(page)).toBe(region);
    expect(region?.textContent).toBe(`Backup cretflow-manual-20261216T091902301Z.db written at ${formatMoment(written.createdAt)}.`);
    expect(region?.querySelector('code')?.textContent).toBe(written.fileName);
    const time = region?.querySelector('time');
    expect(time?.getAttribute('datetime')).toBe(written.createdAt);
    expect(time?.textContent).toMatch(/^\d\d:\d\d$/);
    expect(alert(page)).toBeNull();
    expect(document.activeElement).toBe(button);
    expect(button.getAttribute('aria-disabled')).toBe('false');
  });

  it('backUpNow_BackupCouldNotBeWritten_SaysSoInAnAlertAndCanBeChosenAgain', async () => {
    // Arrange
    let answer: Answer = { status: 500, body: { title: 'The backup could not be written.', status: 500 } };
    const fetch = server({ ...signedIn, [backups]: () => answer });
    const page = await renderSettings();
    const button = action(page);

    // Act
    await click(button);
    const afterTheFailure = { alert: alert(page)?.textContent, status: status(page)?.textContent, disabled: button.getAttribute('aria-disabled') };
    answer = { status: 200, body: written };
    await click(button);

    // Assert
    expect(afterTheFailure).toEqual({
      alert: 'The backup could not be written. The container log says why; try again when that is solved.',
      status: '',
      disabled: 'false',
    });
    expect(requests(fetch, backups)).toHaveLength(2);
    expect(alert(page)).toBeNull();
    expect(status(page)?.querySelector('code')?.textContent).toBe(written.fileName);
  });

  it.each<[string, Route]>([
    ['NoAnswer', () => Promise.reject(new TypeError('Failed to fetch'))],
    ['AnAnswerOfAProxy', { status: 503 }],
    ['AnOkAnswerThatNamesNoBackup', { status: 200, body: { status: 'ok' } }],
    ['AnOkAnswerThatIsNotJson', { status: 200, body: undefined }],
    ['ARefusedRequest', { status: 400, body: { title: 'The anti-forgery token is missing or not valid.' } }],
  ])('backUpNow_%s_SaysThatTheBackupWasNotConfirmedAndCanBeChosenAgain', async (_, route) => {
    // Arrange
    const fetch = server({ ...signedIn, [backups]: route });
    const page = await renderSettings();
    const button = action(page);

    // Act
    await click(button);

    // Assert
    expect(alert(page)?.textContent).toBe('CretFlow did not confirm the backup. Try again in a moment; if it happens again, reload the page.');
    expect(status(page)?.textContent).toBe('');
    expect(button.getAttribute('aria-disabled')).toBe('false');
    await click(button);
    expect(requests(fetch, backups)).toHaveLength(2);
  });

  // A browser keeps a request unfinished, and its connection busy, while the body of the answer is unread. The page
  // needs only the status of an answer that is no backup, so it lets that body go.
  it.each<[string, Answer]>([
    ['BackupCouldNotBeWritten', { status: 500, body: { title: 'The backup could not be written.', status: 500 } }],
    ['RefusedRequest', { status: 400, body: { title: 'The anti-forgery token is missing or not valid.' } }],
  ])('backUpNow_%s_DoesNotLeaveTheBodyOfTheAnswerUnread', async (_, answer) => {
    // Arrange
    server({ ...signedIn, [backups]: answer });
    const page = await renderSettings();

    // Act
    await click(action(page));

    // Assert
    const given = answers.filter((entry) => entry.key === backups).map((entry) => entry.response);
    expect(given).toHaveLength(1);
    expect(given[0].body).not.toBeNull();
    expect(given[0].bodyUsed).toBe(true);
  });

  it('backUpNow_SessionEnded_ShowsTheSignInScreen', async () => {
    // Arrange
    let session: Answer = { status: 200, body: owner };
    server({
      ...signedIn,
      'GET /api/session': () => session,
      [backups]: () => {
        session = { status: 401 };
        return { status: 401 };
      },
    });
    const page = await renderSettings();

    // Act
    await click(action(page));

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Sign in');
    expect(page.querySelector('.sidebar')).toBeNull();
  });
});
