import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { AttentionItem } from '../../api/attention';
import { App } from '../../app/App';

// The attention list on the overview, the sidebar's count, the top bar's state and the actions on the flow page's pause
// notice (S-051), against a fake API: fetch answers per "METHOD /path", as in the other screen tests.

type Answer = { status: number; body?: unknown };
// A route may answer later, for a test that acts while its request is on its way.
type Route = Answer | (() => Answer | Promise<Answer>);

const owner = { userName: 'alex', displayName: 'Alex Example' };
const contosoFlow = '00000000-0000-0000-0000-000000000041';
const fabrikamFlow = '00000000-0000-0000-0000-000000000042';
const northwindFlow = '00000000-0000-0000-0000-000000000043';
const oldFlow = '00000000-0000-0000-0000-000000000044';
const contosoId = '00000000-0000-0000-0000-000000000011';
const googleId = '00000000-0000-0000-0000-000000000021';

const noDetails = { reason: null, providerCode: null, providerError: null, stage: null, scope: null, testingHint: false, secretExpiresOn: null, count: null, threshold: null };

function item(overrides: Partial<AttentionItem> & Pick<AttentionItem, 'id' | 'kind'>): AttentionItem {
  return {
    subject: { kind: 'flow', id: contosoFlow, label: 'Contoso to Clients' },
    firstSeenAt: '2026-12-09T08:00:00Z',
    lastSeenAt: '2026-12-10T09:30:00Z',
    resolvedAt: null,
    details: noDetails,
    explanation: null,
    action: null,
    actions: [],
    failedItems: null,
    heldRemovals: null,
    ...overrides,
  };
}

const flowAction = (kind: string, flowId: string) => ({ kind, connectionId: null, flowId });

const held = item({
  id: '00000000-0000-0000-0000-0000000000a1',
  kind: 'flow.removalsHeld',
  details: { ...noDetails, reason: 'removalsHeld', count: 5, threshold: 3 },
  action: flowAction('removeHeld', contosoFlow),
  actions: [flowAction('removeHeld', contosoFlow), flowAction('keepHeld', contosoFlow)],
  heldRemovals: [
    {
      seriesId: 'series-1',
      events: [
        { linkId: '00000000-0000-0000-0000-0000000000c1', startUtc: '2026-12-14T09:00:00Z', title: 'Weekly sync' },
        { linkId: '00000000-0000-0000-0000-0000000000c2', startUtc: '2026-12-21T09:00:00Z', title: 'Weekly sync' },
        { linkId: '00000000-0000-0000-0000-0000000000c3', startUtc: '2026-12-28T09:00:00Z', title: null },
      ],
    },
    {
      seriesId: null,
      events: [
        { linkId: '00000000-0000-0000-0000-0000000000c4', startUtc: '2026-12-15T13:00:00Z', title: 'Quarterly planning' },
        { linkId: '00000000-0000-0000-0000-0000000000c5', startUtc: '2026-12-16T10:00:00Z', title: null },
      ],
    },
  ],
});

const failed = item({
  id: '00000000-0000-0000-0000-0000000000a2',
  kind: 'flow.itemFailed',
  subject: { kind: 'flow', id: fabrikamFlow, label: 'Fabrikam to Clients' },
  details: { ...noDetails, count: 2 },
  action: flowAction('retryItems', fabrikamFlow),
  actions: [flowAction('retryItems', fabrikamFlow)],
  failedItems: [
    { errorCode: 'google.403.rateLimitExceeded', eventStartUtc: '2026-12-17T10:00:00Z' },
    { errorCode: 'apply.HttpRequestException', eventStartUtc: null },
  ],
});

const quota = item({
  id: '00000000-0000-0000-0000-0000000000a3',
  kind: 'flow.googleUsageLimit',
  subject: { kind: 'flow', id: northwindFlow, label: 'Northwind Traders to Clients' },
  details: { ...noDetails, reason: 'googleQuota', providerCode: 'quotaExceeded' },
  action: flowAction('resumeFlow', northwindFlow),
  actions: [flowAction('resumeFlow', northwindFlow)],
});

const deletion = item({
  id: '00000000-0000-0000-0000-0000000000a4',
  kind: 'flow.deletionIncomplete',
  subject: { kind: 'flow', id: oldFlow, label: 'Old flow' },
  details: { ...noDetails, reason: 'google.unavailable', count: 7 },
  action: flowAction('retryDeletion', oldFlow),
  actions: [flowAction('retryDeletion', oldFlow), flowAction('keepRemaining', oldFlow)],
});

const late = item({
  id: '00000000-0000-0000-0000-0000000000a7',
  kind: 'flow.late',
  subject: { kind: 'flow', id: northwindFlow, label: 'Northwind Traders to Clients' },
  details: noDetails,
});

const calendarMissing = item({
  id: '00000000-0000-0000-0000-0000000000a8',
  kind: 'flow.targetCalendarMissing',
  subject: { kind: 'flow', id: fabrikamFlow, label: 'Fabrikam to Clients' },
  details: { ...noDetails, reason: 'targetCalendarMissing' },
  action: flowAction('resumeFlow', fabrikamFlow),
  actions: [flowAction('resumeFlow', fabrikamFlow)],
  targetCalendar: { name: 'Clients', connectionId: googleId, connectionLabel: 'Fabrikam Google' },
});

const notRunnable = item({
  id: '00000000-0000-0000-0000-0000000000a9',
  kind: 'flow.definitionNotRunnable',
  subject: { kind: 'flow', id: northwindFlow, label: 'Northwind Traders to Clients' },
  details: { ...noDetails, reason: 'definitionNotRunnable' },
  action: flowAction('resumeFlow', northwindFlow),
  actions: [flowAction('resumeFlow', northwindFlow)],
});

const orphans = item({
  id: '00000000-0000-0000-0000-0000000000aa',
  kind: 'flow.orphansKept',
  details: { ...noDetails, reason: 'orphansKept', count: 23, threshold: 20 },
});

const reauthorization = item({
  id: '00000000-0000-0000-0000-0000000000a5',
  kind: 'connection.reauthorizationRequired',
  subject: { kind: 'connection', id: contosoId, label: 'Contoso' },
  details: { ...noDetails, reason: 'grantRejected', providerCode: 'AADSTS700082', providerError: 'invalid_grant', stage: 'refresh' },
  explanation: { text: 'The authorization expired or was revoked.', action: null, guideSection: null },
  action: { kind: 'reauthorize', connectionId: contosoId, flowId: null },
  actions: [{ kind: 'reauthorize', connectionId: contosoId, flowId: null }],
});

const secret = item({
  id: '00000000-0000-0000-0000-0000000000a6',
  kind: 'connection.secretExpiresSoon',
  subject: { kind: 'connection', id: contosoId, label: 'Contoso' },
  details: { ...noDetails, reason: 'secretExpiresSoon', secretExpiresOn: '2026-12-29' },
  action: { kind: 'updateSecret', connectionId: contosoId, flowId: null },
  actions: [{ kind: 'updateSecret', connectionId: contosoId, flowId: null }],
});

// A kind a later story adds, with an action this screen knows and one it does not.
const unknown = item({
  id: '00000000-0000-0000-0000-0000000000a7',
  kind: 'flow.sourceUnusable',
  subject: { kind: 'flow', id: fabrikamFlow, label: 'Fabrikam to Clients' },
  actions: [flowAction('somethingNew', fabrikamFlow)],
});

function flowLine(overrides: Record<string, unknown> = {}) {
  return {
    id: contosoFlow,
    name: 'Contoso to Clients',
    state: 'active',
    pauseReason: null,
    pausedAt: null,
    sourceConnectionId: contosoId,
    sourceConnectionLabel: 'Contoso',
    targetConnectionId: googleId,
    targetConnectionLabel: 'Personal Google',
    targetCalendarName: 'Clients',
    lastRunAt: '2026-12-10T09:58:00Z',
    lastSuccessAt: '2026-12-10T09:58:00Z',
    lastChangeAt: '2026-12-10T09:40:00Z',
    mirroredCount: 184,
    unansweredCount: 2,
    linkCount: 186,
    deletionStuck: false,
    late: false,
    lastRebaselineAt: '2026-12-10T03:00:00Z',
    running: false,
    progress: null,
    ...overrides,
  };
}

let root: Root | undefined;
let container: HTMLElement | undefined;
let routes: Record<string, Route>;
let fetchMock: ReturnType<typeof vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>>;

function server(extra: Record<string, Route>) {
  routes = {
    'GET /api/session': { status: 200, body: owner },
    'GET /api/flows': { status: 200, body: { flows: [] } },
    'GET /api/settings/public-url': { status: 200, body: { publicUrl: 'https://cretflow.example.com/', redirectUri: 'https://cretflow.example.com/oauth/callback' } },
    ...extra,
  };
  fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const route = routes[`${init?.method ?? 'GET'} ${String(input)}`];
    const answer = await (typeof route === 'function' ? route() : (route ?? { status: 404 }));
    return new Response(answer.body === undefined ? null : JSON.stringify(answer.body), { status: answer.status });
  });
  vi.stubGlobal('fetch', fetchMock);
}

function open(...items: AttentionItem[]): Answer {
  return { status: 200, body: { items } };
}

function calls(key: string): number {
  return fetchMock.mock.calls.filter(([input, init]) => `${(init as RequestInit | undefined)?.method ?? 'GET'} ${String(input)}` === key).length;
}

// The JSON bodies of the requests of one "METHOD /path", in the order they were sent.
function sent(key: string): unknown[] {
  return fetchMock.mock.calls
    .filter(([input, init]) => `${(init as RequestInit | undefined)?.method ?? 'GET'} ${String(input)}` === key)
    .map(([, init]) => {
      const body = (init as RequestInit | undefined)?.body;
      return typeof body === 'string' ? (JSON.parse(body) as unknown) : undefined;
    });
}

// The held links an item lists, by id, as the dialog names them in its request (S-055).
const linkIdsOf = (shown: AttentionItem) => (shown.heldRemovals ?? []).flatMap((group) => group.events.map((event) => event.linkId));

// The answer of the server when other links are held than the request named.
const heldChanged = { status: 409, body: { reason: 'heldRemovalsChanged', title: 'The held removals are no longer the ones that were shown, so nothing was changed. Check them again.' } };
const runInProgress = { status: 409, body: { reason: 'runInProgress', title: 'A run of this flow is in progress. Try again when it has ended.' } };

// One more held event than `held`: what a run holds while the dialog is open.
const heldSix: AttentionItem = {
  ...held,
  details: { ...held.details, count: 6 },
  heldRemovals: [...(held.heldRemovals ?? []), { seriesId: 'series-2', events: [{ linkId: '00000000-0000-0000-0000-0000000000c6', startUtc: '2026-12-17T08:00:00Z', title: 'Board review' }] }],
};

async function settle() {
  for (let round = 0; round < 8; round++) {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
  }
}

async function renderAt(address: string): Promise<HTMLElement> {
  window.history.replaceState(null, '', address);
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
  await act(async () => root?.render(<App />));
  await settle();
  return container;
}

async function click(element: Element, detail = 1) {
  await act(async () => (element as HTMLElement).dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0, detail })));
  await settle();
}

function button(scope: ParentNode, text: string): HTMLElement {
  const found = [...scope.querySelectorAll<HTMLElement>('button, a.btn')].find((candidate) => candidate.textContent?.trim() === text);
  if (found === undefined) {
    throw new Error(`No button "${text}".`);
  }

  return found;
}

function buttons(scope: ParentNode): string[] {
  return [...scope.querySelectorAll('.attention-actions button, .attention-actions a.btn')].map((candidate) => candidate.textContent?.trim() ?? '');
}

function row(page: HTMLElement, title: RegExp): HTMLElement {
  const found = [...page.querySelectorAll<HTMLElement>('.attention-item')].find((candidate) => title.test(candidate.querySelector('.attention-title')?.textContent ?? ''));
  if (found === undefined) {
    throw new Error(`No item ${String(title)}.`);
  }

  return found;
}

function dialog(): HTMLElement {
  const found = document.querySelector<HTMLElement>('[role="dialog"]');
  if (found === null) {
    throw new Error('No dialog.');
  }

  return found;
}

const navCount = (page: HTMLElement) => page.querySelector('.nav a[href="/"] .nav-count')?.textContent ?? null;

beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=example-token';
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
});

afterEach(() => {
  act(() => root?.unmount());
  container?.remove();
  root = undefined;
  document.body.innerHTML = '';
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT';
});

describe('Attention list', () => {
  it.each([
    {
      name: 'render_RemovalsHeld_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: held,
      title: 'Contoso to Clients: 5 removals held',
      body: 'A run would remove 5 mirrored events from Google, more than the guard’s limit of 3. CretFlow removed nothing and paused the flow.',
      next: 'Check the events, then remove them from Google or keep them there. The flow resumes after your choice.',
      actions: ['Remove them', 'Keep them'],
      href: `/flows/${contosoFlow}`,
    },
    {
      name: 'render_ItemFailed_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: failed,
      title: 'Fabrikam to Clients: 2 events could not be mirrored',
      body: 'CretFlow tried each of them 8 times and then stopped trying. The flow’s other events are not affected.',
      next: 'Retry now to try them again at the flow’s next run, for example once the cause below is resolved.',
      actions: ['Retry now'],
      href: `/flows/${fabrikamFlow}`,
    },
    {
      name: 'render_GoogleUsageLimit_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: quota,
      title: 'Northwind Traders to Clients: Google usage limit reached',
      body: 'Google refused further changes to the calendar because its usage limit was reached. CretFlow paused the flow: nothing is written to Google until you resume it.',
      next: 'Resume when Google accepts changes again. If the limit is still reached, the flow pauses again and this item comes back.',
      actions: ['Resume'],
      href: `/flows/${northwindFlow}`,
    },
    {
      name: 'render_TargetCalendarMissing_NamesTheCalendarAndConnectionAndOffersResumeAndTheFlow',
      item: calendarMissing,
      title: 'Fabrikam to Clients: target calendar missing',
      body: 'The Google calendar Clients on the connection Fabrikam Google no longer exists. CretFlow paused the flow and wrote nothing elsewhere.',
      next: 'Restore the calendar in Google, then resume. To mirror into another calendar instead, delete this flow and create a new one. If the calendar is still missing, the flow pauses again and this item comes back.',
      actions: ['Resume', 'Open flow'],
      href: `/flows/${fabrikamFlow}`,
    },
    {
      name: 'render_DefinitionNotRunnable_SaysWhatToCorrectAndOffersResumeAndTheFlow',
      item: notRunnable,
      title: 'Northwind Traders to Clients: settings cannot run',
      body: 'The flow’s saved settings cannot run, for example because a step they use no longer exists. CretFlow paused the flow after one failed run.',
      next: 'Open the flow and correct its settings, then resume. If they still cannot run, the flow pauses again and this item comes back.',
      actions: ['Resume', 'Open flow'],
      href: `/flows/${northwindFlow}`,
    },
    {
      name: 'render_DeletionIncomplete_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: deletion,
      title: 'Old flow: deletion incomplete',
      body: '7 events of this flow are still on Google. CretFlow stopped removing them and keeps the flow until you decide.',
      next: 'Retry to remove them again, for example once the Google connection is signed in again, or keep the rest: the flow is deleted and those events stay on Google.',
      actions: ['Retry', 'Keep the rest'],
      href: `/flows/${oldFlow}`,
    },
    {
      // S-056: a removal stopped with only the flow's stop marker left: no event stays, whatever the owner chooses.
      name: 'render_DeletionIncompleteAtTheStopMarker_SaysWhatHappensToTheMarker',
      item: { ...deletion, details: { ...deletion.details, reason: 'deletion.markerNotRemoved', count: 0 } },
      title: 'Old flow: deletion incomplete',
      body: "The flow's events are removed, but its stop marker is still on the Google calendar. CretFlow keeps the flow until it can remove the marker or you decide.",
      next: 'Retry to remove the marker again, for example once the Google connection is signed in again, or keep the rest: the flow is deleted, and CretFlow removes the marker too or tells you to delete it yourself.',
      actions: ['Retry', 'Keep the rest'],
      href: `/flows/${oldFlow}`,
    },
    {
      name: 'render_OrphansKept_ShowsTitleBodyFirstAndLastSeenAndOnlyTheLinkToItsFlow',
      item: orphans,
      title: 'Contoso to Clients: 23 events left on Google',
      body: 'The daily check found 23 events on Google tagged as mirrors of this flow that CretFlow no longer follows. Removing them, with the other removals of the same run, would go above the guard’s limit of 20, so CretFlow left all of them on Google.',
      next: 'Delete the ones you do not need in Google Calendar. Once no more than the limit are left, the next daily check removes the rest and this item closes.',
      actions: ['Open flow'],
      href: `/flows/${contosoFlow}`,
    },
    {
      name: 'render_ReauthorizationRequired_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: reauthorization,
      title: 'Contoso needs re-authorization',
      body: 'The provider refused the authorization. Sign in again to re-authorize the connection.',
      next: null,
      actions: ['Re-authorize'],
      href: `/connections/${contosoId}`,
    },
    {
      name: 'render_SecretExpiresSoon_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: secret,
      title: 'Contoso: client secret expires on 29 Dec 2026',
      body: 'The client secret expires on 29 Dec 2026. Create a new secret and update it in CretFlow.',
      next: null,
      actions: ['Update secret'],
      href: `/connections/${contosoId}`,
    },
    {
      name: 'render_UnknownKind_ShowsTitleBodyFirstAndLastSeenAndActions',
      item: unknown,
      title: 'Fabrikam to Clients needs your attention',
      body: 'CretFlow raised an item that this screen does not describe yet.',
      next: 'Open the flow to see its state.',
      actions: ['Open flow'],
      href: `/flows/${fabrikamFlow}`,
    },
  ])('$name', async ({ item: shown, title, body, next, actions, href }) => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(shown) });

    // Act
    const page = await renderAt('/');

    // Assert
    const found = row(page, /./);
    expect(found.querySelector('.attention-title')?.textContent).toBe(title);
    expect(found.querySelector('.attention-subject')?.getAttribute('href')).toBe(href);
    expect(found.querySelector('.attention-body')?.textContent).toBe(body);
    expect(found.querySelector('.attention-next')?.textContent ?? null).toBe(next);
    expect([...found.querySelectorAll('.attention-meta time')].map((time) => time.getAttribute('datetime'))).toEqual(['2026-12-09T08:00:00Z', '2026-12-10T09:30:00Z']);
    expect(buttons(found)).toEqual(actions);
    expect([...found.querySelectorAll('.attention-actions button')].every((candidate) => candidate.getAttribute('type') === 'button')).toBe(true);
  });

  it('render_ConnectionKinds_LinkToTheirDialogsAndShowTheCode', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(reauthorization, secret) });

    // Act
    const page = await renderAt('/');

    // Assert
    expect(button(row(page, /re-authorization/), 'Re-authorize').getAttribute('href')).toBe(`/connections/${contosoId}?reauthorize=1`);
    expect(button(row(page, /client secret/), 'Update secret').getAttribute('href')).toBe(`/connections/${contosoId}?secret=1`);
    expect(row(page, /re-authorization/).querySelector('.attention-meta code')?.textContent).toBe('AADSTS700082');
    expect([...row(page, /re-authorization/).querySelectorAll('.attention-body')].map((paragraph) => paragraph.textContent)).toContain('The authorization expired or was revoked.');
  });

  // S-053: an item does not say which provider its connection is of, so the reason that a provider refused the client
  // is given in words that hold for a Google OAuth client as well as for a Microsoft 365 app registration.
  it('render_ClientRejectedOfAGoogleConnection_SaysWhatWasRefusedWithoutMicrosoftsTerm', async () => {
    // Arrange
    const refused = item({
      id: '00000000-0000-0000-0000-0000000000ab',
      kind: 'connection.reauthorizationRequired',
      subject: { kind: 'connection', id: googleId, label: 'My Google' },
      details: { ...noDetails, reason: 'clientRejected', providerError: 'invalid_client', stage: 'refresh' },
      explanation: { text: 'Google does not accept the OAuth client: its client id or client secret is wrong, or the client was deleted.', action: null, guideSection: null },
      action: { kind: 'reauthorize', connectionId: googleId, flowId: null },
      actions: [{ kind: 'reauthorize', connectionId: googleId, flowId: null }],
    });
    server({ 'GET /api/attention?state=open': open(refused) });

    // Act
    const page = await renderAt('/');

    // Assert
    const body = [...row(page, /re-authorization/).querySelectorAll('.attention-body')].map((paragraph) => paragraph.textContent ?? '');
    expect(body[0]).toBe('The provider refused the client ID or the client secret. Update the secret or re-authorize with corrected app details.');
    expect(body.filter((paragraph) => /app registration|tenant/i.test(paragraph))).toEqual([]);
  });

  it('render_LateFlow_SaysSoInItsOwnWordsAndOffersOnlyItsFlow', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(late) });

    // Act
    const page = await renderAt('/');

    // Assert
    const lateRow = row(page, /no successful run for over an hour/);
    expect(lateRow.textContent).toContain('Northwind Traders to Clients');
    expect(lateRow.textContent).toContain('closes by itself after the next successful run');
    expect(lateRow.querySelector('.attention-meta code')).toBeNull();
    expect(buttons(lateRow)).toEqual(['Open flow']);
  });

  it('render_UnknownKind_ShowsItsKindAsAReference', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(unknown) });

    // Act
    const page = await renderAt('/');

    // Assert
    expect(row(page, /needs your attention/).querySelector('.attention-meta code')?.textContent).toBe('flow.sourceUnusable');
  });

  it('render_HeldRemovals_ListsTheEventsBySeriesOnRequest', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(held) });
    const page = await renderAt('/');
    const toggle = button(row(page, /removals held/), 'Show the 5 events');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');

    // Act
    await click(toggle);

    // Assert
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    const groups = [...page.querySelectorAll('.held-group')];
    expect(groups.map((group) => group.querySelector('.held-group-head')?.textContent)).toEqual(['Weekly syncSeries · 3 events', 'Single events']);
    expect(groups[0].querySelectorAll('time')).toHaveLength(3);
    expect(groups[1].textContent).toContain('Quarterly planning');
    expect(groups[1].textContent).toContain('Title not kept');
  });

  it('render_FailedItems_ShowsEachWithItsDateReasonAndCode', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(failed) });

    // Act
    const page = await renderAt('/');

    // Assert
    const lines = [...row(page, /could not be mirrored/).querySelectorAll('.attention-failed li')];
    expect(lines).toHaveLength(2);
    expect(lines[0].querySelector('.attention-failed-when')?.textContent).toMatch(/^Event on /);
    expect(lines[0].querySelector('.attention-failed-why')?.textContent).toBe('Google Calendar asked CretFlow to slow down');
    expect(lines[0].querySelector('code')?.textContent).toBe('google.403.rateLimitExceeded');
    expect(lines[1].querySelector('.attention-failed-when')?.textContent).toBe('Event of unknown date');
  });

  it('render_DataWithMarkup_ShowsItAsText', async () => {
    // Arrange
    const markup = '<img src=x onerror=alert(1)>';
    server({
      'GET /api/attention?state=open': open({
        ...held,
        subject: { kind: 'flow', id: contosoFlow, label: markup },
        heldRemovals: [{ seriesId: null, events: [{ linkId: '00000000-0000-0000-0000-0000000000c9', startUtc: '2026-12-15T13:00:00Z', title: markup }] }],
      }),
    });
    const page = await renderAt('/');

    // Act
    await click(button(page, 'Show the 1 events'));

    // Assert
    expect(page.querySelector('.attention img')).toBeNull();
    expect(page.querySelector('.attention-subject')?.textContent).toBe(markup);
    expect(page.querySelector('.held-title')?.textContent).toBe(markup);
  });

  it('render_LoadFails_SaysSoAndTryAgainShowsTheItems', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': { status: 500 } });
    const page = await renderAt('/');
    expect(page.querySelector('.attention [role="alert"]')?.textContent).toContain('Could not load the attention items.');
    routes['GET /api/attention?state=open'] = open(quota);

    // Act
    await click(button(page.querySelector('.attention') as HTMLElement, 'Try again'));

    // Assert
    expect(page.querySelectorAll('.attention-item')).toHaveLength(1);
    expect(page.querySelector('.attention [role="alert"]')).toBeNull();
  });

  it('render_NoItems_ShowsNothing', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open() });

    // Act
    const page = await renderAt('/');

    // Assert
    expect(page.querySelector('.attention')).toBeNull();
    expect(navCount(page)).toBeNull();
  });
});

describe('Attention actions', () => {
  it('removeHeld_Confirmed_PostsRemoveAndListsTheItemAsResolvedAndTheCountDrops', async () => {
    // Arrange
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    expect(navCount(page)).toBe('1');

    // Act
    await click(button(row(page, /removals held/), 'Remove them'));
    const box = dialog().querySelector<HTMLInputElement>('input[type="checkbox"]');
    await act(async () => box?.click());
    await click(button(dialog(), 'Remove 5 events'));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    const resolved = page.querySelector('.attention-item.resolved');
    expect(resolved?.querySelector('.attention-body')?.textContent).toBe('The flow resumed and runs now: it removes the 5 events from Google.');
    expect(resolved?.querySelector('.badge')?.textContent).toBe('Resolved');
    expect(document.activeElement).toBe(resolved);
    expect(page.querySelector('.attention .section-head .muted')?.textContent).toBe('0 open');
    expect(navCount(page)).toBeNull();
  });

  it('removeHeld_Dialog_NamesTheCountAndEventsAndWhatEachChoiceDoes', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(held) });
    const page = await renderAt('/');

    // Act
    await click(button(row(page, /removals held/), 'Remove them'));

    // Assert
    const shown = dialog();
    expect(shown.querySelector('h2')?.textContent).toBe('Remove 5 events from Google?');
    expect(shown.querySelectorAll('.held-group')).toHaveLength(2);
    expect(shown.querySelectorAll('time')).toHaveLength(5);
    expect(shown.textContent).toContain('deletes these 5 events from your Google calendar');
    expect(shown.textContent).toContain('If they should stay on Google, cancel and choose Keep them.');
    expect(document.activeElement?.textContent).toBe('Cancel');
  });

  it('removeHeld_ConfirmWithoutTheBoxOrByADoubleClick_SendsNothing', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(held) });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Remove them'));

    // Act
    await click(button(dialog(), 'Remove 5 events'));
    const missing = dialog().querySelector('[role="alert"]')?.textContent;
    const box = dialog().querySelector<HTMLInputElement>('input[type="checkbox"]');
    await act(async () => box?.click());
    await click(button(dialog(), 'Remove 5 events'), 2);

    // Assert
    expect(missing).toBe('Tick the box to confirm the removal.');
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(0);
    expect(dialog()).toBeDefined();
  });

  it('keepHeld_Confirmed_PostsKeep', async () => {
    // Arrange
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));
    expect(dialog().querySelector('h2')?.textContent).toBe('Keep 5 events on Google?');
    expect(dialog().textContent).toContain('CretFlow no longer changes or removes them');

    // Act
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(1);
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(0);
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toContain('The 5 events stay on Google');
  });

  it('keepHeld_Cancelled_SendsNothingAndReturnsTheFocus', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(held) });
    const page = await renderAt('/');
    const opener = button(row(page, /removals held/), 'Keep them');
    await click(opener);

    // Act
    await click(button(dialog(), 'Cancel'));

    // Assert
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(document.activeElement).toBe(opener);
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(0);
  });

  it.each([
    { name: 'retryItems_Clicked_PostsAtOnce', shown: failed, label: 'Retry now', path: `POST /api/flows/${fabrikamFlow}/retry-items/retry`, status: 204, done: 'CretFlow tries the events again at the flow’s next run.' },
    { name: 'resumeFlow_Clicked_PostsAtOnce', shown: quota, label: 'Resume', path: `POST /api/flows/${northwindFlow}/resume`, status: 204, done: 'The flow resumed and runs now.' },
    { name: 'resumeFlow_TargetCalendarMissing_PostsAtOnce', shown: calendarMissing, label: 'Resume', path: `POST /api/flows/${fabrikamFlow}/resume`, status: 204, done: 'The flow resumed and runs now.' },
    { name: 'resumeFlow_DefinitionNotRunnable_PostsAtOnce', shown: notRunnable, label: 'Resume', path: `POST /api/flows/${northwindFlow}/resume`, status: 204, done: 'The flow resumed and runs now.' },
    { name: 'retryDeletion_Clicked_PostsAtOnce', shown: deletion, label: 'Retry', path: `POST /api/flows/${oldFlow}/deletion/retry`, status: 202, done: 'CretFlow is removing the remaining events again.' },
  ])('$name', async ({ shown, label, path, status, done }) => {
    // Arrange
    let items = [shown];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [path]: () => {
        items = [];
        return { status, body: status === 202 ? { remaining: 7 } : undefined };
      },
    });
    const page = await renderAt('/');

    // Act
    await click(button(page.querySelector('.attention-item') as HTMLElement, label));

    // Assert
    expect(calls(path)).toBe(1);
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe(done);
  });

  it('retryItems_ClickedTwiceAtOnce_PostsOnce', async () => {
    // Arrange
    server({
      'GET /api/attention?state=open': open(failed),
      [`POST /api/flows/${fabrikamFlow}/retry-items/retry`]: { status: 204 },
    });
    const page = await renderAt('/');
    const retry = button(row(page, /could not be mirrored/), 'Retry now');

    // Act
    await act(async () => {
      retry.click();
      retry.click();
    });
    await settle();

    // Assert
    expect(calls(`POST /api/flows/${fabrikamFlow}/retry-items/retry`)).toBe(1);
  });

  it('render_UnknownKindWithAKnownAction_OffersTheActionAndTheLinkToItsFlow', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open({ ...unknown, actions: [flowAction('resumeFlow', fabrikamFlow)], action: flowAction('resumeFlow', fabrikamFlow) }) });

    // Act
    const page = await renderAt('/');

    // Assert
    const found = row(page, /needs your attention/);
    expect(buttons(found)).toEqual(['Resume', 'Open flow']);
    expect(found.querySelector('.attention-code')?.textContent).toBe('Code flow.sourceUnusable');
  });

  it('keepRemaining_Confirmed_PostsDeletionKeep', async () => {
    // Arrange
    let items = [deletion];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${oldFlow}/deletion/keep`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /deletion incomplete/), 'Keep the rest'));
    expect(dialog().textContent).toContain('Its 7 events that were not removed stay on Google');

    // Act
    await click(button(dialog(), 'Keep the rest and delete'));

    // Assert
    expect(calls(`POST /api/flows/${oldFlow}/deletion/keep`)).toBe(1);
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('The flow is deleted. Its remaining events stay on Google.');
  });

  // S-056: a removal stuck with only the flow's stop marker left has no events that could stay: the dialog asks to delete
  // the flow, and the item then says only that it is deleted.
  it('keepRemaining_OnlyTheStopMarkerLeft_AsksToDeleteTheFlowAndSaysItIsDeleted', async () => {
    // Arrange
    let items = [{ ...deletion, details: { ...deletion.details, reason: 'deletion.markerNotRemoved', count: 0 } }];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${oldFlow}/deletion/keep`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /deletion incomplete/), 'Keep the rest'));
    const asked = [dialog().querySelector('h2')?.textContent, dialog().querySelector('.body')?.textContent];

    // Act
    await click(button(dialog(), 'Delete the flow'));

    // Assert
    expect(asked).toEqual([
      'Delete the flow now?',
      'Old flow is deleted now. Its events are already removed from Google; CretFlow removes its stop marker too, or tells you when the marker has to stay.',
    ]);
    expect(calls(`POST /api/flows/${oldFlow}/deletion/keep`)).toBe(1);
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('The flow is deleted.');
  });

  // S-039: the flow is deleted, and its stop marker stays because the Google connection must be signed in again.
  it('keepRemaining_AnsweredMarkerLeft_SaysToDeleteTheMarkerInGoogleBeforeTheItemResolves', async () => {
    // Arrange
    let items = [deletion];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${oldFlow}/deletion/keep`]: () => {
        items = [];
        return { status: 200, body: { markerLeft: true } };
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /deletion incomplete/), 'Keep the rest'));

    // Act
    await click(button(dialog(), 'Keep the rest and delete'));
    const text = dialog().textContent;
    await click(button(dialog(), 'Close'));

    // Assert
    expect(text).toContain('Delete that event in Google Calendar yourself');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('The flow is deleted. Its remaining events stay on Google.');
  });

  it('action_Inactive_SaysSoInsideTheItemAndKeepsTheList', async () => {
    // Arrange
    server({
      'GET /api/attention?state=open': open(failed, quota),
      [`POST /api/flows/${northwindFlow}/resume`]: { status: 503, body: { title: 'This CretFlow instance is not active.', reason: 'instanceNotActive' } },
    });
    const page = await renderAt('/');

    // Act
    await click(button(row(page, /usage limit/), 'Resume'));

    // Assert
    expect(row(page, /usage limit/).querySelector('.attention-notice')?.textContent).toBe('This instance is not active. Another instance holds the lease.');
    expect(page.querySelectorAll('.attention-item:not(.resolved)')).toHaveLength(2);
  });

  it('action_Failed_SaysCouldNotAndTryAgain', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(failed), [`POST /api/flows/${fabrikamFlow}/retry-items/retry`]: { status: 500 } });
    const page = await renderAt('/');

    // Act
    await click(button(page, 'Retry now'));

    // Assert
    expect(row(page, /could not be mirrored/).querySelector('[role="alert"]')?.textContent).toBe('Could not retry the events. Try again.');
  });

  // S-056: while its request is on its way an action's button is disabled, which takes the focus off it. After a
  // refusal the focus goes to the item's row, as after a success, so that the keyboard goes on from the item that says
  // why nothing changed.
  it.each([
    { name: 'action_Conflict_FocusesTheItemsRow', answer: { status: 409, body: { reason: 'notPaused', state: 'disabled', pauseReason: null } } },
    { name: 'action_NoLease_FocusesTheItemsRow', answer: { status: 503, body: { title: 'This CretFlow instance is not active.', reason: 'instanceNotActive' } } },
    { name: 'action_Failed_FocusesTheItemsRow', answer: { status: 500 } },
  ])('$name', async ({ answer }) => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(failed, quota), [`POST /api/flows/${northwindFlow}/resume`]: answer });
    const page = await renderAt('/');
    const resume = button(row(page, /usage limit/), 'Resume');
    act(() => resume.focus());

    // Act
    await click(resume);

    // Assert
    const item = row(page, /usage limit/);
    expect(item.querySelector('.attention-notice')).not.toBeNull();
    expect(document.activeElement).toBe(item);
  });

  it('keepHeld_DialogClosedWhileTheRequestIsOnItsWayAndRefused_FocusesTheItemsRow', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => undefined;
    server({
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => new Promise<Answer>((resolve) => (answer = resolve)),
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));
    await click(button(dialog(), 'Keep 5 events'));
    await click(button(dialog(), 'Cancel'));

    // Act
    await act(async () => answer(runInProgress));
    await settle();

    // Assert
    const item = row(page, /removals held/);
    expect(item.querySelector('.attention-notice')?.textContent).toBe('A run of this flow is in progress. Try again when it has ended.');
    expect(document.activeElement).toBe(item);
  });

  it('action_SignedOut_EndsTheSession', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(quota), [`POST /api/flows/${northwindFlow}/resume`]: { status: 401 } });
    const page = await renderAt('/');
    routes['GET /api/session'] = { status: 401 };
    routes['GET /api/setup'] = { status: 404 };

    // Act
    await click(button(page, 'Resume'));

    // Assert
    expect(page.querySelector('.sidebar')).toBeNull();
    expect(page.querySelector('input[type="password"]')).not.toBeNull();
  });

  it('action_NotFound_ListsTheItemAsAlreadyResolved', async () => {
    // Arrange
    let items = [quota];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${northwindFlow}/resume`]: () => {
        items = [];
        return { status: 404 };
      },
    });
    const page = await renderAt('/');

    // Act
    await click(button(page, 'Resume'));

    // Assert
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('This item was already resolved.');
  });

  it('action_ConflictAndTheItemIsGone_ListsItAsAlreadyResolved', async () => {
    // Arrange
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
        items = [];
        return { status: 409, body: { reason: 'nothingHeld' } };
      },
    });
    const page = await renderAt('/');
    await click(button(page, 'Keep them'));

    // Act
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('This item was already resolved.');
  });

  it('removeHeld_DisabledFlow_OffersTheDecisionAndSaysItIsAppliedWhenTheFlowRunsAgain', async () => {
    // Arrange: an open item of a flow can always be answered (S-054); a disabled flow stays disabled.
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      'GET /api/flows': { status: 200, body: { flows: [flowLine({ state: 'disabled' })] } },
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    const found = row(page, /removals held/);
    const offered = buttons(found);
    const note = found.querySelector('.attention-notice')?.textContent;
    const next = found.querySelector('.attention-next')?.textContent;

    // Act
    await click(button(found, 'Remove them'));
    const does = dialog().querySelector('.held-does p')?.textContent;
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 5 events'));

    // Assert
    expect(offered).toEqual(['Remove them', 'Keep them']);
    expect(note).toBe('The flow is disabled. You can answer now: your answer is applied when the flow runs again, and it stays disabled until you enable it.');
    expect(next).toBe('Check the events, then remove them from Google or keep them there.');
    expect(does).toBe('Remove them: the flow stays disabled. When it runs again after you enable it, it deletes these 5 events from your Google calendar. Your appointments in Microsoft 365 are not touched.');
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('Answered. The flow stays disabled; when it runs again, it removes the 5 events from Google.');
  });

  it('resumeFlow_TargetCalendarMissingOfADisabledFlow_SaysTheFlowStaysDisabled', async () => {
    // Arrange
    let items = [calendarMissing];
    server({
      'GET /api/attention?state=open': () => open(...items),
      'GET /api/flows': { status: 200, body: { flows: [flowLine({ id: fabrikamFlow, state: 'disabled' })] } },
      [`POST /api/flows/${fabrikamFlow}/resume`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    const found = row(page, /target calendar missing/);
    expect(found.querySelector('.attention-notice')?.textContent).toContain('The flow is disabled.');

    // Act
    await click(button(found, 'Resume'));

    // Assert
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('Answered. The flow stays disabled; it writes to Google again once you enable it.');
  });

  it('resumeFlow_FlowPausedForAnotherReason_SaysTheFlowStaysPaused', async () => {
    // Arrange
    let items = [quota];
    server({
      'GET /api/attention?state=open': () => open(...items),
      'GET /api/flows': { status: 200, body: { flows: [flowLine({ id: northwindFlow, state: 'paused', pauseReason: 'targetReauthorization' })] } },
      [`POST /api/flows/${northwindFlow}/resume`]: () => {
        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    const found = row(page, /usage limit/);
    expect(found.querySelector('.attention-notice')?.textContent).toBe('The flow is paused for another reason. You can answer now: your answer is applied when the flow runs again.');

    // Act
    await click(button(found, 'Resume'));

    // Assert
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('Answered. The flow stays paused for its other reason; it writes to Google again once that is resolved.');
  });

  it('action_NothingHeldAndTheItemStaysOpen_SaysNothingChangedAndKeepsTheItem', async () => {
    // Arrange
    server({
      'GET /api/attention?state=open': open(held),
      'GET /api/flows': { status: 200, body: { flows: [flowLine({ state: 'paused', pauseReason: 'removalsHeld' })] } },
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: { status: 409, body: { reason: 'nothingHeld' } },
    });
    const page = await renderAt('/');
    await click(button(page, 'Keep them'));

    // Act
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(row(page, /removals held/).querySelector('.attention-notice')?.textContent).toBe('The flow is no longer waiting for this decision, so nothing was changed.');
    expect(page.querySelector('.attention-item.resolved')).toBeNull();
  });

  it('action_NotPaused_SaysTheStateAndKeepsTheItem', async () => {
    // Arrange
    server({
      'GET /api/attention?state=open': open(quota),
      [`POST /api/flows/${northwindFlow}/resume`]: { status: 409, body: { reason: 'notPaused', state: 'disabled', pauseReason: null } },
    });
    const page = await renderAt('/');

    // Act
    await click(button(page, 'Resume'));

    // Assert
    expect(row(page, /usage limit/).querySelector('.attention-notice')?.textContent).toBe('The flow is disabled, not paused for this reason, so there is nothing to resume.');
  });

  it.each([
    { name: 'removeHeld_Confirmed_SendsTheLinksTheDialogListed', label: 'Remove them', confirm: 'Remove 5 events', path: 'remove', tick: true },
    { name: 'keepHeld_Confirmed_SendsTheLinksTheDialogListed', label: 'Keep them', confirm: 'Keep 5 events', path: 'keep', tick: false },
  ])('$name', async ({ label, confirm, path, tick }) => {
    // Arrange
    server({
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/${path}`]: { status: 204 },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), label));
    if (tick) {
      await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    }

    // Act
    await click(button(dialog(), confirm));

    // Assert
    expect(sent(`POST /api/flows/${contosoFlow}/held-removals/${path}`)).toEqual([{ linkIds: linkIdsOf(held) }]);
    expect(linkIdsOf(held)).toHaveLength(5);
  });

  it('removeHeld_ServerAnswersThatOtherEventsAreHeld_ShowsThemInTheDialogAndSendsAgainOnlyWhenConfirmed', async () => {
    // Arrange: a run holds another set after the dialog's last read and before the server takes the request (S-055).
    let items = [held];
    let posts = 0;
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        posts += 1;
        if (posts === 1) {
          items = [heldSix];
          return heldChanged;
        }

        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Remove them'));
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());

    // Act
    await click(button(dialog(), 'Remove 5 events'));
    const shown = dialog();
    const afterTheRefusal = {
      title: shown.querySelector('h2')?.textContent,
      notice: shown.querySelector('[role="alert"]')?.textContent,
      noticeHasTheFocus: document.activeElement === shown.querySelector('[role="alert"]'),
      ticked: shown.querySelector<HTMLInputElement>('input[type="checkbox"]')?.checked,
      events: shown.querySelectorAll('time').length,
      inTheItem: row(page, /removals held/).querySelector('.attention-notice')?.textContent ?? null,
      resolved: page.querySelector('.attention-item.resolved') !== null,
    };
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 6 events'));

    // Assert
    expect(afterTheRefusal).toEqual({
      title: 'Remove 6 events from Google?',
      notice: 'The held events changed since this dialog opened. Check them again before you confirm.',
      noticeHasTheFocus: true,
      ticked: false,
      events: 6,
      inTheItem: null,
      resolved: false,
    });
    expect(sent(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toEqual([{ linkIds: linkIdsOf(held) }, { linkIds: linkIdsOf(heldSix) }]);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.attention-item.resolved .attention-body')?.textContent).toBe('The flow resumed and runs now: it removes the 6 events from Google.');
  });

  it('removeHeld_CancelledAfterTheServerAnsweredThatOtherEventsAreHeld_TheListShowsWhatIsHeldNow', async () => {
    // Arrange
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        items = [heldSix];
        return heldChanged;
      },
    });
    const page = await renderAt('/');
    const opener = button(row(page, /removals held/), 'Remove them');
    await click(opener);
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 5 events'));
    const titleBehindTheDialog = row(page, /removals held/).querySelector('.attention-title')?.textContent;

    // Act
    await click(button(dialog(), 'Cancel'));

    // Assert
    expect(titleBehindTheDialog).toBe('Contoso to Clients: 5 removals held');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(row(page, /removals held/).querySelector('.attention-title')?.textContent).toBe('Contoso to Clients: 6 removals held');
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
    expect(page.querySelector('.attention-item.resolved')).toBeNull();
  });

  it('removeHeld_DialogClosedWhileTheRequestIsOnItsWayAndOtherEventsAreHeld_SaysSoInTheItemAndShowsWhatIsHeldNow', async () => {
    // Arrange: the request is sent; the dialog is closed before the server answers that other events are held.
    let items = [held];
    let answer: (value: Answer) => void = () => undefined;
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => new Promise<Answer>((resolve) => (answer = resolve)),
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Remove them'));
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 5 events'));
    const sentBeforeClosing = calls(`POST /api/flows/${contosoFlow}/held-removals/remove`);
    await click(button(dialog(), 'Cancel'));

    // Act
    items = [heldSix];
    await act(async () => answer(heldChanged));
    await settle();

    // Assert
    expect(sentBeforeClosing).toBe(1);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    const item = row(page, /removals held/);
    expect(item.querySelector('.attention-title')?.textContent).toBe('Contoso to Clients: 6 removals held');
    expect(item.querySelector('.attention-notice')?.textContent).toBe('Other events are held now than the ones you checked, so nothing was changed. Open the decision again to check them.');
    expect(page.querySelector('.attention-item.resolved')).toBeNull();
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
  });

  it('keepHeld_WhileTheRequestIsOnItsWay_TheConfirmationKeepsTheFocusAndIsMarkedUnavailable', async () => {
    // Arrange: the confirmation is chosen with the keyboard, and the server has not answered yet. A button that is
    // disabled gives its focus away to the page behind the dialog in a browser.
    let answer: (value: Answer) => void = () => undefined;
    server({
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => new Promise<Answer>((resolve) => (answer = resolve)),
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));
    const confirm = button(dialog(), 'Keep 5 events');
    confirm.focus();

    // Act
    await click(confirm);
    await click(confirm);

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(1);
    expect(document.querySelector('[role="dialog"]')).not.toBeNull();
    expect(document.activeElement).toBe(confirm);
    expect({ disabled: (confirm as HTMLButtonElement).disabled, unavailable: confirm.getAttribute('aria-disabled') }).toEqual({ disabled: false, unavailable: 'true' });
    await act(async () => answer({ status: 204 }));
    await settle();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });

  it('keepHeld_ServerAnswersThatARunIsInProgress_SaysSoInTheDialogAndSendsTheSameEventsAgainWhenConfirmed', async () => {
    // Arrange: a run of the flow is under way when the answer arrives, so the server refuses it and changes nothing
    // (S-055); after the run the same answer is taken.
    let items = [held];
    let posts = 0;
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
        posts += 1;
        if (posts === 1) {
          return runInProgress;
        }

        items = [];
        return { status: 204 };
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));
    const confirm = button(dialog(), 'Keep 5 events');
    confirm.focus();

    // Act
    await click(confirm);
    const shown = dialog();
    const afterTheRefusal = {
      title: shown.querySelector('h2')?.textContent,
      notice: shown.querySelector('[role="alert"]')?.textContent,
      focus: document.activeElement?.textContent,
      unavailable: confirm.getAttribute('aria-disabled'),
      events: shown.querySelectorAll('time').length,
      inTheItem: row(page, /removals held/).querySelector('.attention-notice')?.textContent ?? null,
    };
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(afterTheRefusal).toEqual({
      title: 'Keep 5 events on Google?',
      notice: 'A run of this flow is in progress. Try again when it has ended.',
      focus: 'Keep 5 events',
      unavailable: null,
      events: 5,
      inTheItem: null,
    });
    expect(sent(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toEqual([{ linkIds: linkIdsOf(held) }, { linkIds: linkIdsOf(held) }]);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.attention-item.resolved')).not.toBeNull();
  });

  it('removeHeld_ServerAnswersThatARunIsInProgress_KeepsTheTickAndShowsTheEventsAsTheyAreWhenAskedAgain', async () => {
    // Arrange: the run that was under way held another set; the next confirmation reads the item and shows it.
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        items = [heldSix];
        return runInProgress;
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Remove them'));
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 5 events'));
    const ticked = dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.checked;

    // Act
    await click(button(dialog(), 'Remove 5 events'));

    // Assert
    expect(ticked).toBe(true);
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
    expect(dialog().querySelector('h2')?.textContent).toBe('Remove 6 events from Google?');
    expect(dialog().querySelector('[role="alert"]')?.textContent).toBe('The held events changed since this dialog opened. Check them again before you confirm.');
    expect(row(page, /removals held/).querySelector('.attention-notice')).toBeNull();
  });

  it('keepHeld_DialogClosedWhileTheRequestIsOnItsWayAndARunIsInProgress_SaysSoInTheItem', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => undefined;
    server({
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => new Promise<Answer>((resolve) => (answer = resolve)),
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));
    await click(button(dialog(), 'Keep 5 events'));
    await click(button(dialog(), 'Cancel'));

    // Act
    await act(async () => answer(runInProgress));
    await settle();

    // Assert
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(row(page, /removals held/).querySelector('.attention-notice')?.textContent).toBe('A run of this flow is in progress. Try again when it has ended.');
    expect(page.querySelector('.attention-item.resolved')).toBeNull();
  });

  it('keepHeld_ServerAnswersThatOtherEventsAreHeldAndTheItemIsResolvedSince_SaysSoInTheDialog', async () => {
    // Arrange
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
        items = [];
        return heldChanged;
      },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));

    // Act
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(1);
    expect(dialog().textContent).toContain('This item was already resolved.');
    expect([...dialog().querySelectorAll('footer button')].map((candidate) => candidate.textContent)).toEqual(['Close']);
  });

  it('removeHeld_HeldEventsChangedBeforeTheConfirmation_ShowsTheNewEventsAndSendsNothingUntilConfirmedAgain', async () => {
    // Arrange: a run held another set while the dialog was open.
    const extra = { linkId: '00000000-0000-0000-0000-0000000000c6', startUtc: '2026-12-17T08:00:00Z', title: 'Board review' };
    const changedHeld = { ...held, details: { ...held.details, count: 6 }, heldRemovals: [...(held.heldRemovals ?? []), { seriesId: null, events: [extra] }] };
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: { status: 204 },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Remove them'));
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    items = [changedHeld];

    // Act
    await click(button(dialog(), 'Remove 5 events'));
    const sentFirst = calls(`POST /api/flows/${contosoFlow}/held-removals/remove`);
    const shown = dialog();
    const title = shown.querySelector('h2')?.textContent;
    const notice = shown.querySelector('[role="alert"]')?.textContent;
    const ticked = shown.querySelector<HTMLInputElement>('input[type="checkbox"]')?.checked;
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 6 events'));

    // Assert
    expect(sentFirst).toBe(0);
    expect(title).toBe('Remove 6 events from Google?');
    expect(notice).toBe('The held events changed since this dialog opened. Check them again before you confirm.');
    expect(ticked).toBe(false);
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
  });

  it('keepHeld_ResolvedBeforeTheConfirmation_SaysSoAndSendsNothing', async () => {
    // Arrange
    let items = [held];
    server({
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: { status: 204 },
    });
    const page = await renderAt('/');
    await click(button(row(page, /removals held/), 'Keep them'));
    items = [];

    // Act
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(0);
    expect(dialog().textContent).toContain('This item was already resolved.');
  });

  it('removeHeld_CountDiffersFromTheListedEvents_NamesTheEventsTheRequestApproves', async () => {
    // Arrange: the item's count was taken at the run; the held links are what "Remove them" approves.
    server({ 'GET /api/attention?state=open': open({ ...held, details: { ...held.details, count: 7 } }) });
    const page = await renderAt('/');

    // Act
    await click(button(row(page, /removals held/), 'Remove them'));

    // Assert
    expect(dialog().querySelector('h2')?.textContent).toBe('Remove 5 events from Google?');
    expect(button(dialog(), 'Remove 5 events')).toBeDefined();
  });

  it('removeHeld_NoEventsListed_OffersNoConfirmation', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open({ ...held, heldRemovals: [] }) });
    const page = await renderAt('/');

    // Act
    await click(button(row(page, /removals held/), 'Remove them'));

    // Assert
    expect(dialog().textContent).toContain('CretFlow could not list the events');
    expect(dialog().querySelector('input[type="checkbox"]')).toBeNull();
    expect([...dialog().querySelectorAll('footer button')].map((candidate) => candidate.textContent)).toEqual(['Cancel']);
  });

  it('dialog_ItemResolvedMeanwhile_SaysSoAndSendsNothing', async () => {
    // Arrange
    let items = [held];
    server({ 'GET /api/attention?state=open': () => open(...items) });
    const page = await renderAt('/');
    items = [];

    // Act
    await click(button(page, 'Remove them'));

    // Assert
    expect(dialog().textContent).toContain('This item was already resolved.');
    expect(dialog().textContent).not.toContain('Remove 5 events');
  });
});

describe('Top bar and sidebar', () => {
  it('render_OpenItemsAndFlows_CountsEachThingOnceAndLinksToTheOverview', async () => {
    // Arrange: an item about a healthy-looking flow, a flow paused with its item, a flow waiting for its connection's
    // re-authorization item, and a late flow without an item.
    server({
      'GET /api/attention?state=open': open(held, failed, reauthorization),
      'GET /api/flows': {
        status: 200,
        body: {
          flows: [
            flowLine({ state: 'paused', pauseReason: 'removalsHeld' }),
            flowLine({ id: fabrikamFlow, name: 'Fabrikam to Clients' }),
            flowLine({ id: northwindFlow, name: 'Northwind Traders to Clients', state: 'paused', pauseReason: 'sourceReauthorization' }),
            flowLine({ id: oldFlow, name: 'Old flow', late: true }),
            flowLine({ id: '00000000-0000-0000-0000-000000000045', name: 'Robin Sample to Clients' }),
          ],
        },
      },
    });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect([...page.querySelectorAll('.health .health-part')].map((part) => part.textContent)).toEqual(['3 open items', '1 flow needs attention', '1 healthy']);
    expect(page.querySelector('.health')?.getAttribute('href')).toBe('/');
    expect(navCount(page)).toBe('3');
  });

  it('render_ItemsWithoutFlows_CountsTheItems', async () => {
    // Arrange
    server({ 'GET /api/attention?state=open': open(secret) });

    // Act
    const page = await renderAt('/settings');

    // Assert
    expect([...page.querySelectorAll('.health .health-part')].map((part) => part.textContent)).toEqual(['1 open item', 'No flows yet']);
  });
});

describe('Flow page pause notice', () => {
  // The flow page reads only its own flow (S-054), which answers its list line's fields as well.
  const flowDetail = (line: Record<string, unknown>) => ({
    status: 200,
    body: {
      ...line,
      connectionsFixed: true,
      version: 3,
      definition: {
        nodes: [
          { id: 'source', type: 'microsoft365.calendar.changes', connectionId: contosoId, settings: { daysBack: 7, daysAhead: 120, intervalMinutes: 2 }, position: { x: 0, y: 0 } },
          { id: 'shape', type: 'calendar.shape', connectionId: null, settings: { detailLevel: 'titleTimeLocation', marks: { unanswered: '[?]', tentative: '[~]', declined: '[x]' } }, position: { x: 1, y: 0 } },
          { id: 'target', type: 'google.calendar.mirror', connectionId: googleId, settings: { calendarId: 'clients', calendarName: 'Clients' }, position: { x: 2, y: 0 } },
        ],
        edges: [],
        settings: { guard: { minimum: 3, percent: 25 } },
      },
      definitionSavedAt: '2026-12-09T08:00:00Z',
      createdAt: '2026-12-01T08:00:00Z',
      lastRunAt: null,
      lastSuccessAt: null,
      nextDueAt: null,
      lastRebaselineAt: null,
      nextRebaselineAt: null,
      // The list line's own fields, as GET /api/flows/{id} answers them from the same read model.
      ...line,
    },
  });
  const flowServer = (pauseReason: string | null, extra: Record<string, Route> = {}, state = 'paused') =>
    server({
      [`GET /api/flows/${contosoFlow}`]: flowDetail(flowLine({ state, pauseReason, pausedAt: state === 'paused' ? '2026-12-10T09:00:00Z' : null })),
      'GET /api/flows': { status: 200, body: { flows: [flowLine({ state, pauseReason })] } },
      'GET /api/connections': { status: 200, body: { connections: [] } },
      'GET /api/node-types': { status: 200, body: { nodeTypes: [], flowSettings: { settingsSchema: {}, defaultSettings: {} } } },
      ...extra,
    });

  it('render_RemovalsHeld_OffersRemoveAndKeepAndNamesThem', async () => {
    // Arrange
    flowServer('removalsHeld');

    // Act
    const page = await renderAt(`/flows/${contosoFlow}`);

    // Assert
    const notice = page.querySelector('.flow-pause') as HTMLElement;
    expect([...notice.querySelectorAll('button')].map((candidate) => candidate.textContent)).toEqual(['Remove them', 'Keep them']);
    expect(notice.textContent).toContain('choose Remove them or Keep them');
  });

  it('removeHeld_FromTheFlowPage_ConfirmsWithTheEventsAndPosts', async () => {
    // Arrange
    let paused = true;
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': () => open(...(paused ? [held] : [])),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        paused = false;
        routes['GET /api/flows'] = { status: 200, body: { flows: [flowLine()] } };
        routes[`GET /api/flows/${contosoFlow}`] = flowDetail(flowLine());
        return { status: 204 };
      },
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Remove them'));
    expect(dialog().querySelectorAll('.held-dialog time')).toHaveLength(5);
    const box = dialog().querySelector<HTMLInputElement>('input[type="checkbox"]');

    // Act
    await act(async () => box?.click());
    await click(button(dialog(), 'Remove 5 events'));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toBe(1);
    expect(page.querySelector('.flow-pause')).toBeNull();
    expect(page.querySelector('.flow-notice')?.textContent).toBe('The flow resumed and runs now: it removes the 5 events from Google.');
    expect(document.activeElement?.closest('.flow-notice')).not.toBeNull();
  });

  it('keepHeld_FromTheFlowPageRefused_SaysWhyOnThePage', async () => {
    // Arrange
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: { status: 409, body: { reason: 'nothingHeld' } },
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Keep them'));

    // Act
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(page.querySelector('.flow-notice')?.textContent).toBe('The flow is no longer waiting for this decision, so nothing was changed.');
    expect(document.activeElement?.closest('.flow-notice')).not.toBeNull();
  });

  it('removeHeld_FromTheFlowPageAndTheServerAnswersThatARunIsInProgress_SaysSoInTheDialogAndNothingOnThePage', async () => {
    // Arrange
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: runInProgress,
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Remove them'));
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());

    // Act
    await click(button(dialog(), 'Remove 5 events'));

    // Assert
    expect(dialog().querySelector('[role="alert"]')?.textContent).toBe('A run of this flow is in progress. Try again when it has ended.');
    expect(dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.checked).toBe(true);
    expect(page.querySelector('.flow-notice')).toBeNull();
    expect(page.querySelector('.flow-pause')).not.toBeNull();
  });

  it('keepHeld_FromTheFlowPageWithTheDialogClosedWhileTheRequestIsOnItsWayAndARunIsInProgress_SaysSoOnThePage', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => undefined;
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => new Promise<Answer>((resolve) => (answer = resolve)),
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Keep them'));
    await click(button(dialog(), 'Keep 5 events'));
    await click(button(dialog(), 'Cancel'));

    // Act
    await act(async () => answer(runInProgress));
    await settle();

    // Assert
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.flow-notice')?.textContent).toBe('A run of this flow is in progress. Try again when it has ended.');
  });

  it('keepHeld_FromTheFlowPageAndTheServerAnswersThatOtherEventsAreHeld_ShowsThemInTheDialogAndSaysNothingOnThePage', async () => {
    // Arrange
    let items = [held];
    let posts = 0;
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
        posts += 1;
        if (posts === 1) {
          items = [heldSix];
          return heldChanged;
        }

        items = [];
        routes['GET /api/flows'] = { status: 200, body: { flows: [flowLine()] } };
        routes[`GET /api/flows/${contosoFlow}`] = flowDetail(flowLine());
        return { status: 204 };
      },
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Keep them'));

    // Act
    await click(button(dialog(), 'Keep 5 events'));
    const afterTheRefusal = {
      title: dialog().querySelector('h2')?.textContent,
      notice: dialog().querySelector('[role="alert"]')?.textContent,
      onThePage: page.querySelector('.flow-notice')?.textContent ?? null,
      stillPaused: page.querySelector('.flow-pause') !== null,
    };
    await click(button(dialog(), 'Keep 6 events'));

    // Assert
    expect(afterTheRefusal).toEqual({
      title: 'Keep 6 events on Google?',
      notice: 'The held events changed since this dialog opened. Check them again before you confirm.',
      onThePage: null,
      stillPaused: true,
    });
    expect(sent(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toEqual([{ linkIds: linkIdsOf(held) }, { linkIds: linkIdsOf(heldSix) }]);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.flow-notice')?.textContent).toBe('The flow resumed and runs now. The 6 events stay on Google; CretFlow no longer changes them.');
  });

  it('keepHeld_FromTheFlowPageWithTheDialogClosedWhileTheRequestIsOnItsWayAndOtherEventsAreHeld_SaysSoOnThePage', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => undefined;
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => new Promise<Answer>((resolve) => (answer = resolve)),
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Keep them'));
    await click(button(dialog(), 'Keep 5 events'));
    await click(button(dialog(), 'Cancel'));

    // Act
    await act(async () => answer(heldChanged));
    await settle();

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(1);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.flow-notice')?.textContent).toBe('Other events are held now than the ones you checked, so nothing was changed. Open the decision again to check them.');
    expect(page.querySelector('.flow-pause')).not.toBeNull();
  });

  it('removeHeld_FromTheFlowPageTriedAgainAfterAFailureWhenOtherEventsAreHeld_SaysOnThePageThatNothingWasChanged', async () => {
    // Arrange: the request fails; "Try again" repeats it with the links that were listed, and other links are held now.
    let posts = 0;
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': open(held),
      [`POST /api/flows/${contosoFlow}/held-removals/remove`]: () => {
        posts += 1;
        return posts === 1 ? { status: 500 } : heldChanged;
      },
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Remove them'));
    await act(async () => dialog().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click());
    await click(button(dialog(), 'Remove 5 events'));
    const failed = page.querySelector('.flow-notices') as HTMLElement;
    const sayingFailed = failed.querySelector('b')?.textContent;

    // Act
    await click(button(failed, 'Try again'));

    // Assert
    expect(sayingFailed).toBe('Could not remove the events. Try again.');
    expect(sent(`POST /api/flows/${contosoFlow}/held-removals/remove`)).toEqual([{ linkIds: linkIdsOf(held) }, { linkIds: linkIdsOf(held) }]);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(page.querySelector('.flow-notice')?.textContent).toBe('Other events are held now than the ones you checked, so nothing was changed. Open the decision again to check them.');
  });

  it.each([
    { name: 'resume_GoogleQuota_PostsResumeAtOnce', reason: 'googleQuota', label: 'Resume' },
    { name: 'resume_TargetCalendarMissing_PostsResumeAtOnce', reason: 'targetCalendarMissing', label: 'Try again' },
    { name: 'resume_DefinitionNotRunnable_PostsResumeAtOnce', reason: 'definitionNotRunnable', label: 'Resume' },
  ])('$name', async ({ reason, label }) => {
    // Arrange
    flowServer(reason, { [`POST /api/flows/${contosoFlow}/resume`]: { status: 204 } });
    const page = await renderAt(`/flows/${contosoFlow}`);

    // Act
    await click(button(page.querySelector('.flow-pause') as HTMLElement, label));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/resume`)).toBe(1);
    expect(page.querySelector('.flow-notice')?.textContent).toBe('The flow resumed and runs now.');
  });

  it('keepHeld_DisabledFlowWithAnOpenItem_OffersTheDecisionOnTheFlowPage', async () => {
    // Arrange
    let items = [held];
    flowServer(
      null,
      {
        'GET /api/attention?state=open': () => open(...items),
        [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
          items = [];
          return { status: 204 };
        },
      },
      'disabled',
    );
    const page = await renderAt(`/flows/${contosoFlow}`);
    const notice = page.querySelector('.flow-open-item') as HTMLElement;
    const text = notice.textContent;

    // Act
    await click(button(notice, 'Keep them'));
    const does = dialog().querySelector('.held-does p')?.textContent;
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(text).toContain('5 removals held: your decision is still open');
    expect(text).toContain('your answer is applied when the flow runs again');
    expect(does).toBe('Keep them: the 5 events stay on your Google calendar as they are now. CretFlow no longer changes or removes them. The flow stays disabled.');
    expect(calls(`POST /api/flows/${contosoFlow}/held-removals/keep`)).toBe(1);
    expect(page.querySelector('.flow-open-item')).toBeNull();
    expect(page.querySelector('.flow-notice')?.textContent).toBe('Answered. The 5 events stay on Google; CretFlow no longer changes them. The flow stays disabled.');
  });

  it('render_PausedForTheItemsReason_ShowsOnlyThePauseNotice', async () => {
    // Arrange
    flowServer('removalsHeld', { 'GET /api/attention?state=open': open(held) });

    // Act
    const page = await renderAt(`/flows/${contosoFlow}`);

    // Assert
    expect(page.querySelector('.flow-open-item')).toBeNull();
    expect(page.querySelectorAll('.flow-pause')).toHaveLength(1);
  });

  it('render_TargetCalendarMissing_SaysToRestoreTheCalendarOrDeleteTheFlowAndOffersOnlyTryAgain', async () => {
    // Arrange: a flow's target calendar is not changed on its connection (S-054).
    flowServer('targetCalendarMissing');

    // Act
    const page = await renderAt(`/flows/${contosoFlow}`);

    // Assert
    const notice = page.querySelector('.flow-pause') as HTMLElement;
    expect([...notice.querySelectorAll('a, button')].map((candidate) => candidate.textContent)).toEqual(['Try again']);
    expect(notice.textContent).toContain('Restore it in Google, then choose Try again. To mirror into another calendar instead, delete this flow and create a new one.');
  });

  it('resumeFlow_DisabledFlowWithAnOpenItem_SaysTheFlowStaysDisabledOnTheFlowPage', async () => {
    // Arrange
    let items: AttentionItem[] = [{ ...notRunnable, subject: { kind: 'flow', id: contosoFlow, label: 'Contoso to Clients' }, actions: [flowAction('resumeFlow', contosoFlow)] }];
    flowServer(
      null,
      {
        'GET /api/attention?state=open': () => open(...items),
        [`POST /api/flows/${contosoFlow}/resume`]: () => {
          items = [];
          return { status: 204 };
        },
      },
      'disabled',
    );
    const page = await renderAt(`/flows/${contosoFlow}`);
    const notice = page.querySelector('.flow-open-item') as HTMLElement;
    expect(notice.textContent).toContain('Settings cannot run: still open');

    // Act
    await click(button(notice, 'Resume'));

    // Assert
    expect(calls(`POST /api/flows/${contosoFlow}/resume`)).toBe(1);
    expect(page.querySelector('.flow-notice')?.textContent).toBe('Answered. The flow stays disabled; it writes to Google again once you enable it.');
    expect(page.querySelector('.flow-notice')?.textContent).not.toContain('resumed');
  });

  it('keepHeld_FromTheFlowPage_ThePagePillAndSidebarAgreeWithTheFlowsOwnAnswer', async () => {
    // Arrange: wave 6 with S-054, the flow page reads GET /api/flows/{id}, the pill and the sidebar the list and the
    // open items; before and after the answer all of them say the same.
    let items = [held];
    flowServer('removalsHeld', {
      'GET /api/attention?state=open': () => open(...items),
      [`POST /api/flows/${contosoFlow}/held-removals/keep`]: () => {
        items = [];
        routes['GET /api/flows'] = { status: 200, body: { flows: [flowLine()] } };
        routes[`GET /api/flows/${contosoFlow}`] = flowDetail(flowLine());
        return { status: 204 };
      },
    });
    const page = await renderAt(`/flows/${contosoFlow}`);
    const parts = () => [...page.querySelectorAll('.health .health-part')].map((part) => part.textContent);
    const before = { badge: page.querySelector('.flow-head .badge')?.textContent, pill: parts(), nav: navCount(page) };

    // Act
    await click(button(page.querySelector('.flow-pause') as HTMLElement, 'Keep them'));
    await click(button(dialog(), 'Keep 5 events'));

    // Assert
    expect(before).toEqual({ badge: 'Paused', pill: ['1 open item'], nav: '1' });
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Healthy');
    expect(parts()).toEqual(['1 healthy']);
    expect(navCount(page)).toBeNull();
  });

  it('render_PausedForReauthorization_OffersOnlyTheReauthorization', async () => {
    // Arrange
    flowServer('sourceReauthorization');

    // Act
    const page = await renderAt(`/flows/${contosoFlow}`);

    // Assert
    const notice = page.querySelector('.flow-pause') as HTMLElement;
    expect(notice.querySelectorAll('button')).toHaveLength(0);
    expect([...notice.querySelectorAll('a.btn')].map((candidate) => candidate.textContent)).toEqual(['Re-authorize']);
  });
});

function contosoConnection(overrides: Record<string, unknown> = {}) {
  return {
    id: contosoId,
    provider: 'microsoft365',
    label: 'Contoso',
    providerSettings: { clientId: '00000000-0000-0000-0000-0000000000b1', tenantId: '00000000-0000-0000-0000-0000000000a1', shape: 'web', calendarAccess: null, redirectChoice: 'public' },
    accountName: 'mirror@contoso.example.com',
    state: 'connected',
    reason: null,
    providerCode: null,
    secretSet: true,
    secretExpiresOn: '2026-12-29',
    warning: 'secretExpiresSoon',
    secretExpiry: null,
    grantedScopes: [],
    requiredScopes: [],
    consentedAt: '2026-12-01T09:00:00Z',
    lastRefreshAt: '2026-12-10T09:00:00Z',
    grantExpiresAt: null,
    targetCalendarId: null,
    targetCalendarName: null,
    usedBy: [],
    ...overrides,
  };
}

// Every request that is not a read.
const changes = () => fetchMock.mock.calls.filter(([, init]) => ((init as RequestInit | undefined)?.method ?? 'GET') !== 'GET');

describe('Connections address', () => {
  it('render_SecretInTheAddress_OpensTheSecretDialogAndSendsNothing', async () => {
    // Arrange
    server({ 'GET /api/connections': { status: 200, body: { connections: [contosoConnection()] } } });

    // Act
    await renderAt(`/connections/${contosoId}?secret=1`);

    // Assert
    expect(dialog().querySelector('h2')?.textContent).toContain('secret');
    expect(window.location.search).toBe('');
    expect(changes()).toEqual([]);
  });

  it.each([
    { name: 'render_SecretNotOne_OpensNothing', address: `/connections/${contosoId}?secret=yes`, connection: contosoConnection() },
    {
      name: 'render_SecretForAGoogleConnection_OpensNothing',
      address: `/connections/${googleId}?secret=1`,
      connection: contosoConnection({ id: googleId, provider: 'google', label: 'Personal Google', secretSet: false, warning: null, secretExpiresOn: null }),
    },
  ])('$name', async ({ address, connection }) => {
    // Arrange
    Element.prototype.scrollIntoView = vi.fn();
    server({ 'GET /api/connections': { status: 200, body: { connections: [connection] } } });

    // Act
    await renderAt(address);

    // Assert
    expect(window.location.search).toBe('');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(changes()).toEqual([]);
  });
});
