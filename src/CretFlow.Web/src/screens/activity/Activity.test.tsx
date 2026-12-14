import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { LinkHistory, QuietEntry, RunEntry, RunItem, RunWithItems } from '../../api/runs';
import { Activity } from './Activity';

// The activity screen against a fake API: fetch is replaced and answers per "METHOD /path?query", as in the flows tests.
// The screen shows times in UTC here, so the texts do not depend on the machine's time zone.

type Answer = { status: number; body?: unknown };
type Route = Answer | (() => Answer) | (() => Promise<Answer>);

const flowId = '00000000-0000-0000-0000-000000000041';
const otherFlowId = '00000000-0000-0000-0000-000000000042';
const runId = '00000000-0000-0000-0000-000000000201';
const olderRunId = '00000000-0000-0000-0000-000000000202';
const linkId = '00000000-0000-0000-0000-000000000301';
const secondLinkId = '00000000-0000-0000-0000-000000000302';
const subject = 'Contoso review';

const counts = (overrides: Partial<RunEntry['counts']> = {}) => ({ read: 0, created: 0, updated: 0, removed: 0, retired: 0, recreated: 0, skipped: 0, failed: 0, ...overrides });

function runEntry(overrides: Partial<RunEntry> = {}): RunEntry {
  return {
    kind: 'run',
    id: runId,
    flowId,
    flowName: 'Contoso to Clients',
    flowVersion: 7,
    reason: 'schedule',
    note: null,
    startedAt: '2026-12-10T09:40:00Z',
    durationMilliseconds: 1400,
    outcome: 'failedItems',
    counts: counts({ read: 12, created: 2, updated: 1, failed: 1 }),
    nodes: [],
    items: null,
    ...overrides,
  };
}

function quietEntry(overrides: Partial<QuietEntry> = {}): QuietEntry {
  return { kind: 'quiet', flowId, flowName: 'Contoso to Clients', hourStart: '2026-12-10T08:00:00Z', runs: 30, lastRunAt: '2026-12-10T08:58:00Z', ...overrides };
}

function item(overrides: Partial<RunItem> = {}): RunItem {
  return {
    id: '00000000-0000-0000-0000-000000000401',
    runId,
    position: 0,
    recordedAt: '2026-12-10T09:40:01Z',
    action: 'created',
    linkId,
    nodeId: 'target',
    title: subject,
    eventStart: '2026-12-15T10:00:00Z',
    errorCode: null,
    note: null,
    fields: [{ field: 'time', before: null, after: '2026-12-15T10:00:00Z/2026-12-15T11:00:00Z', beforeKept: true }],
    ...overrides,
  };
}

const fourItems: RunItem[] = [
  item({ id: '00000000-0000-0000-0000-000000000401', position: 0 }),
  item({ id: '00000000-0000-0000-0000-000000000402', position: 1, title: 'Fabrikam planning', linkId: secondLinkId }),
  item({
    id: '00000000-0000-0000-0000-000000000403',
    position: 2,
    action: 'updated',
    title: 'Weekly sync',
    fields: [{ field: 'time', before: '2026-12-16T10:00:00Z/2026-12-16T10:30:00Z', after: '2026-12-16T11:00:00Z/2026-12-16T11:30:00Z', beforeKept: true }],
  }),
  item({
    id: '00000000-0000-0000-0000-000000000404',
    position: 3,
    action: 'failed',
    title: 'Northwind Traders call',
    linkId: null,
    errorCode: 'google.403.rateLimitExceeded',
    fields: [],
  }),
];

function runWithItems(items: RunItem[] = fourItems): RunWithItems {
  const run: Partial<RunEntry> = runEntry();
  delete run.kind;
  return { ...(run as Omit<RunEntry, 'kind' | 'items'>), items };
}

const listAddress = '/api/runs?limit=50';

let root: Root | undefined;
let container: HTMLElement | undefined;
let routes: Record<string, Route>;
let fetchMock: ReturnType<typeof vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>>;
let sessionEnded: ReturnType<typeof vi.fn<() => void>>;

function server(initial: Record<string, Route>) {
  routes = { 'GET /api/flows': { status: 200, body: { flows: [] } }, ...initial };
  fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const route = routes[`${init?.method ?? 'GET'} ${String(input)}`];
    const answer = typeof route === 'function' ? await route() : (route ?? { status: 404 });
    return new Response(answer.body === undefined ? null : JSON.stringify(answer.body), { status: answer.status });
  });
  vi.stubGlobal('fetch', fetchMock);
}

function requested(): string[] {
  return fetchMock.mock.calls.map(([input]) => String(input));
}

const realTimeout = globalThis.setTimeout;

async function settle(rounds = 6) {
  for (let round = 0; round < rounds; round++) {
    await act(async () => {
      await new Promise((resolve) => realTimeout(resolve, 0));
    });
  }
}

async function wait(milliseconds: number) {
  await act(async () => {
    await new Promise((resolve) => realTimeout(resolve, milliseconds));
  });
  await settle();
}

async function renderAt(address: string): Promise<HTMLElement> {
  window.history.replaceState(null, '', address);
  container = document.createElement('div');
  container.className = 'content';
  document.body.append(container);
  root = createRoot(container);
  sessionEnded = vi.fn<() => void>();
  await act(async () => root?.render(<Activity onSessionEnded={sessionEnded} timeZone="UTC" />));
  await settle();
  return container;
}

function button(scope: ParentNode, text: string): HTMLButtonElement {
  const found = [...scope.querySelectorAll<HTMLButtonElement>('button')].find((candidate) => candidate.textContent?.trim() === text);
  if (found === undefined) {
    throw new Error(`No button "${text}".`);
  }

  return found;
}

async function click(element: Element) {
  await act(async () => (element as HTMLElement).dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 })));
  await settle();
}

async function choose(select: HTMLSelectElement, value: string) {
  await act(async () => {
    select.value = value;
    select.dispatchEvent(new Event('change', { bubbles: true }));
  });
  await settle();
}

async function type(input: HTMLInputElement, value: string) {
  const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
  await act(async () => {
    setValue?.call(input, value);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}

async function press(key: string, target: EventTarget = document.activeElement ?? document.body) {
  await act(async () => target.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })));
  await settle();
}

function selects(page: HTMLElement): HTMLSelectElement[] {
  return [...page.querySelectorAll<HTMLSelectElement>('.act-filter select')];
}

function sentences(scope: ParentNode): string[] {
  return [...scope.querySelectorAll('.act-sentence')].map((element) => element.textContent ?? '');
}

function countTexts(page: HTMLElement): string[] {
  return [...page.querySelectorAll('.act-count')].map((element) => element.textContent ?? '');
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

describe('Activity', () => {
  it('render_RunThatCreatedTwoUpdatedOneAndFailedOne_ShowsTheCountsAndShowItemsShowsTheFourSentences', async () => {
    // Arrange
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } },
      [`GET /api/runs/${runId}`]: { status: 200, body: runWithItems() },
    });
    const page = await renderAt('/activity');

    // Act
    const toggle = button(page, 'Show items');
    await click(toggle);

    // Assert
    expect(countTexts(page)).toEqual(['2 created', '1 updated', '1 failed']);
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(sentences(page)).toEqual([
      'Contoso review created',
      'Fabrikam planning created',
      'Weekly sync moved from 10:00 to 11:00',
      'Northwind Traders call failed: Google Calendar asked CretFlow to slow down',
    ]);
    expect(page.querySelector('.act-error')?.textContent).toContain('CretFlow tries it again in later runs.');
    expect(page.querySelector('.act-error code')?.textContent).toBe('google.403.rateLimitExceeded');
    const list = document.getElementById(toggle.getAttribute('aria-controls') ?? '');
    expect(list?.closest('.act-run')?.contains(toggle)).toBe(true);
    expect(toggle.compareDocumentPosition(list as Node) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('render_RunAndRow_ShowTimeFlowReasonAndOutcome', async () => {
    // Arrange
    server({
      'GET /api/flows': { status: 200, body: { flows: [{ id: flowId, name: 'Contoso to Clients' }] } },
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry({ reason: 'rebaseline', note: 'deltaRejected' })], next: null } },
    });

    // Act
    const page = await renderAt('/activity');

    // Assert
    const row = page.querySelector('.act-run');
    expect(row?.querySelector('.act-time')?.textContent).toBe('09:40');
    expect(row?.querySelector('.act-flow')?.getAttribute('href')).toBe(`/flows/${flowId}`);
    expect(row?.querySelector('.act-sub')?.textContent).toContain('Re-baseline: delta state rejected');
    expect(row?.querySelector('.badge')?.textContent).toBe('Some items failed');
    expect(page.querySelector('.act-day-title')?.textContent).toBe('Today');
  });

  it('render_FoldedHour_IsOneRow', async () => {
    // Arrange
    server({ [`GET ${listAddress}`]: { status: 200, body: { entries: [quietEntry()], next: null } } });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelectorAll('.act-run')).toHaveLength(1);
    expect(page.querySelector('.act-quiet')?.textContent).toContain('30 quiet checks between 08:00 and 08:58');
  });

  it('render_QuietHoursOfOneFlowInARow_AreOneRowAndAChangeBetweenThemSplitsThem', async () => {
    // Arrange
    const entries = [
      quietEntry({ hourStart: '2026-12-10T09:00:00Z', lastRunAt: '2026-12-10T09:58:00Z' }),
      quietEntry(),
      quietEntry({ hourStart: '2026-12-10T07:00:00Z', lastRunAt: '2026-12-10T07:58:00Z' }),
      runEntry({ startedAt: '2026-12-10T06:30:00Z' }),
      quietEntry({ hourStart: '2026-12-10T05:00:00Z', lastRunAt: '2026-12-10T05:58:00Z' }),
    ];
    server({ [`GET ${listAddress}`]: { status: 200, body: { entries, next: null } } });

    // Act
    const page = await renderAt('/activity');

    // Assert
    const quiet = [...page.querySelectorAll('.act-quiet')].map((row) => row.querySelector('.act-quiet-text')?.textContent);
    expect(quiet).toEqual(['90 quiet checks between 07:00 and 09:58', '30 quiet checks between 05:00 and 05:58']);
  });

  it('olderRuns_QuietHourCutByThePageEnd_StaysOneRowAndThePagesAreLoadedOnRequest', async () => {
    // Arrange
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry(), quietEntry({ runs: 12 })], next: '2026-12-10T08:30:00Z' } },
      [`GET /api/runs?before=${encodeURIComponent('2026-12-10T08:30:00Z')}&limit=50`]: {
        status: 200,
        body: { entries: [quietEntry({ runs: 18, lastRunAt: '2026-12-10T08:28:00Z' }), runEntry({ id: olderRunId, startedAt: '2026-12-10T07:00:00Z' })], next: null },
      },
    });
    const page = await renderAt('/activity');

    // Act
    await click(button(page, 'Older runs'));

    // Assert
    expect(page.querySelectorAll('.act-quiet')).toHaveLength(1);
    expect(page.querySelector('.act-quiet')?.textContent).toContain('30 quiet checks between 08:00 and 08:58');
    expect(page.querySelectorAll('.act-run')).toHaveLength(3);
    expect(page.textContent).toContain('That is the whole kept history.');
    expect(page.querySelector('.act-older button')).toBeNull();
  });

  it('filters_FlowAndFailed_SendTheirParametersAndShowOnlyWhatReturns', async () => {
    // Arrange
    const failedRun = runEntry({ id: olderRunId, flowId: otherFlowId, flowName: 'Fabrikam to Clients', items: [fourItems[3]] });
    server({
      'GET /api/flows': {
        status: 200,
        body: {
          flows: [
            { id: flowId, name: 'Contoso to Clients' },
            { id: otherFlowId, name: 'Fabrikam to Clients' },
          ],
        },
      },
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry(), quietEntry()], next: null } },
      [`GET /api/runs?flowId=${otherFlowId}&limit=50`]: {
        status: 200,
        body: { entries: [runEntry({ id: olderRunId, flowId: otherFlowId, flowName: 'Fabrikam to Clients' })], next: null },
      },
      [`GET /api/runs?flowId=${otherFlowId}&outcome=failed&limit=50`]: { status: 200, body: { entries: [failedRun], next: null } },
    });
    const page = await renderAt('/activity');
    const [flow, outcome] = selects(page);

    // Act
    await choose(flow, otherFlowId);
    await choose(outcome, 'failed');

    // Assert
    expect(requested()).toContain(`/api/runs?flowId=${otherFlowId}&limit=50`);
    expect(requested()).toContain(`/api/runs?flowId=${otherFlowId}&outcome=failed&limit=50`);
    expect(window.location.search).toBe(`?flow=${otherFlowId}&outcome=failed`);
    expect(page.querySelectorAll('.act-run')).toHaveLength(1);
    expect(page.querySelector('.act-run')?.getAttribute('data-run-id')).toBe(olderRunId);

    await click(button(page, 'Show items'));
    expect(sentences(page)).toEqual(['Northwind Traders call failed: Google Calendar asked CretFlow to slow down']);
    expect(requested()).not.toContain(`/api/runs/${olderRunId}`);
  });

  it('render_AddressWithAFlow_ReadsThatFlowsRunsAndSelectsIt', async () => {
    // Arrange
    server({
      'GET /api/flows': { status: 200, body: { flows: [{ id: flowId, name: 'Contoso to Clients' }] } },
      [`GET /api/runs?flowId=${flowId}&limit=50`]: { status: 200, body: { entries: [runEntry()], next: null } },
    });

    // Act
    const page = await renderAt(`/activity?flow=${flowId}`);

    // Assert
    expect(selects(page)[0].value).toBe(flowId);
    expect(page.querySelectorAll('.act-run')).toHaveLength(1);
  });

  it('render_InterruptedRunAsTheApiAnswersIt_IsListedInterrupted', async () => {
    // Arrange
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry({ outcome: 'interrupted', durationMilliseconds: null, counts: counts({ created: 1 }) })], next: null } },
    });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelector('.act-run .badge')?.textContent).toBe('Interrupted');
    expect(page.querySelector('.act-run .act-explain')?.textContent).toContain('The run stopped before its end');
  });

  it('render_SucceededRunWhoseCheckLeftTheOrphans_SaysSoInItsRow', async () => {
    // Arrange
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry({ outcome: 'succeeded', reason: 'rebaseline', note: 'orphansKept', counts: counts() })], next: null } },
    });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelector('.act-run .act-explain')?.textContent).toContain('CretFlow left all of them on Google: see Needs your attention.');
  });

  it('render_RunThatFailedAsAWhole_SaysWhyAndHasNoItemsToShow', async () => {
    // Arrange
    const failed = runEntry({
      outcome: 'failed',
      counts: counts(),
      items: [],
      nodes: [{ nodeId: 'source', position: 0, counts: counts(), durationMilliseconds: 80, outcome: 'failed' }],
    });
    server({ [`GET /api/runs?outcome=failed&limit=50`]: { status: 200, body: { entries: [failed], next: null } } });

    // Act
    const page = await renderAt('/activity?outcome=failed');

    // Assert
    expect(page.querySelector('.act-run .badge')?.textContent).toBe('Failed');
    expect(page.querySelector('.act-run .act-explain')?.textContent).toContain('The calendar could not be read');
    expect(page.querySelector('.act-nochange')?.textContent).toBe('No changes');
    expect(page.querySelector('.act-toggle button')).toBeNull();
  });

  it('render_Loading_SaysSo', async () => {
    // Arrange
    server({ [`GET ${listAddress}`]: () => new Promise<Answer>(() => {}) });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelector('[role="status"]')?.textContent).toBe('Loading the activity…');
  });

  it('render_NothingRanYet_ShowsTheEmptyState', async () => {
    // Arrange
    server({ [`GET ${listAddress}`]: { status: 200, body: { entries: [], next: null } } });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('Nothing has run yet.');
    expect(page.querySelector('.empty a')?.getAttribute('href')).toBe('/flows');
  });

  it('render_SessionEnded_EndsTheSession', async () => {
    // Arrange
    server({ [`GET ${listAddress}`]: { status: 401 } });

    // Act
    await renderAt('/activity');

    // Assert
    expect(sessionEnded).toHaveBeenCalled();
  });

  it.each([
    ['no answer', { status: 500 }],
    ['an inactive instance', { status: 503, body: { reason: 'instanceNotActive' } }],
  ])('render_%s_ShowsTheFailureAndTryAgainReadsAgain', async (_name, failure) => {
    // Arrange
    let answers = 0;
    server({ [`GET ${listAddress}`]: () => (answers++ === 0 ? failure : { status: 200, body: { entries: [runEntry()], next: null } }) });
    const page = await renderAt('/activity');
    expect(page.querySelector('[role="alert"] b')?.textContent).toBe('Could not load the activity.');

    // Act
    await click(button(page, 'Try again'));

    // Assert
    expect(page.querySelectorAll('.act-run')).toHaveLength(1);
  });

  it('showItems_RunRemovedByTheRetentionWhileOpen_SaysItIsNoLongerKept', async () => {
    // Arrange
    server({ [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } }, [`GET /api/runs/${runId}`]: { status: 404 } });
    const page = await renderAt('/activity');

    // Act
    await click(button(page, 'Show items'));

    // Assert
    expect(page.querySelector('.act-panel')?.textContent).toContain('This run is no longer kept.');
  });

  it('showItems_ItemsCouldNotBeRead_OffersTryAgain', async () => {
    // Arrange
    let answers = 0;
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } },
      [`GET /api/runs/${runId}`]: () => (answers++ === 0 ? { status: 500 } : { status: 200, body: runWithItems() }),
    });
    const page = await renderAt('/activity');
    await click(button(page, 'Show items'));

    // Act
    await click(button(page.querySelector('.act-panel') as HTMLElement, 'Try again'));

    // Assert
    expect(sentences(page)).toHaveLength(4);
  });

  it('render_RunAddressOfARunNoLongerKept_SaysSo', async () => {
    // Arrange
    server({ [`GET /api/runs/${runId}`]: { status: 404 } });

    // Act
    const page = await renderAt(`/activity?run=${runId}`);

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('This run is no longer kept.');
  });

  it('render_RunAddress_ShowsThatRunWithItsItems', async () => {
    // Arrange
    server({ [`GET /api/runs/${runId}`]: { status: 200, body: runWithItems() } });

    // Act
    const page = await renderAt(`/activity?run=${runId}`);

    // Assert
    expect(sentences(page)).toHaveLength(4);
    expect(page.querySelector('.act-more-link a')?.getAttribute('href')).toBe(`/activity?flow=${flowId}`);
  });

  it('render_ManyItemsInOneRun_ShowsThemFiftyAtATime', async () => {
    // Arrange
    const many = Array.from({ length: 120 }, (_, index) => item({ id: `00000000-0000-0000-0000-${String(index).padStart(12, '0')}`, position: index }));
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry({ counts: counts({ created: 120 }) })], next: null } },
      [`GET /api/runs/${runId}`]: { status: 200, body: runWithItems(many) },
    });
    const page = await renderAt('/activity');
    await click(button(page, 'Show items'));
    expect(page.querySelectorAll('.act-item')).toHaveLength(50);

    // Act
    await click(button(page, 'Show 50 more of 70'));

    // Assert
    expect(page.querySelectorAll('.act-item')).toHaveLength(100);
  });

  it('history_OpenedFromAnItem_ShowsTheAppointmentAcrossRunsAndEscapeReturnsTheFocus', async () => {
    // Arrange
    const history: LinkHistory = {
      linkId,
      flowId,
      linkState: 'active',
      targetEventId: 'cf0000',
      items: [
        item({
          id: '00000000-0000-0000-0000-000000000411',
          action: 'updated',
          title: 'Contoso review and demo',
          fields: [
            { field: 'title', before: subject, after: 'Contoso review and demo', beforeKept: true },
            { field: 'location', before: null, after: null, beforeKept: false },
          ],
        }),
        item({ id: '00000000-0000-0000-0000-000000000412', runId: olderRunId }),
      ],
    };
    server({
      'GET /api/flows': { status: 200, body: { flows: [{ id: flowId, name: 'Contoso to Clients' }] } },
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } },
      [`GET /api/runs/${runId}`]: { status: 200, body: runWithItems() },
      [`GET /api/links/${linkId}/history`]: { status: 200, body: history },
    });
    const page = await renderAt('/activity');
    await click(button(page, 'Show items'));
    const opener = page.querySelector<HTMLButtonElement>('.act-history-button') as HTMLButtonElement;
    opener.focus();

    // Act
    await click(opener);

    // Assert
    const drawer = document.querySelector('[role="dialog"]') as HTMLElement;
    expect(window.location.search).toBe(`?link=${linkId}`);
    expect(drawer.querySelector('h2')?.textContent).toBe('Contoso review and demo');
    expect(document.activeElement).toBe(drawer.querySelector('h2'));
    expect(drawer.querySelector('.act-link .badge')?.textContent).toBe('Mirrored');
    expect(sentences(drawer)).toEqual(['Contoso review renamed to Contoso review and demo', 'Contoso review created']);
    expect(drawer.querySelector('.act-fields')?.textContent).toContain('not kept');
    expect(drawer.querySelector(`a[href="/activity?run=${olderRunId}"]`)).not.toBeNull();

    await press('Escape');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(window.location.search).toBe('');
    expect(document.activeElement).toBe(opener);
  });

  it('history_AppointmentNoLongerKept_SaysSo', async () => {
    // Arrange
    server({ [`GET /api/links/${linkId}/history`]: { status: 404 }, [`GET ${listAddress}`]: { status: 200, body: { entries: [], next: null } } });

    // Act
    await renderAt(`/activity?link=${linkId}`);

    // Assert
    expect(document.querySelector('[role="dialog"]')?.textContent).toContain('Nothing is kept of this appointment any more.');
  });

  it('search_TitleWithMatches_ShowsTheAppointmentsAndKeepsTheTextOutOfTheAddressAndTheStorage', async () => {
    // Arrange
    const console = vi.spyOn(globalThis.console, 'log');
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } },
      'GET /api/runs/search?q=Contoso+review': {
        status: 200,
        body: {
          items: [
            { flowId, flowName: 'Contoso to Clients', item: item({ action: 'updated', fields: [fourItems[2].fields[0]] }) },
            { flowId, flowName: 'Contoso to Clients', item: item({ id: '00000000-0000-0000-0000-000000000499' }) },
          ],
        },
      },
    });
    const page = await renderAt('/activity');

    // Act
    await type(page.querySelector('input[type="search"]') as HTMLInputElement, 'Contoso review');
    await wait(350);

    // Assert
    expect(requested()).toContain('/api/runs/search?q=Contoso+review');
    expect(page.querySelectorAll('.act-group')).toHaveLength(1);
    expect(page.querySelector('.act-group h3')?.textContent).toBe(subject);
    expect(sentences(page)).toEqual(['Contoso review moved from 10:00 to 11:00', 'Contoso review created']);
    expect(window.location.href).not.toContain('Contoso');
    expect(JSON.stringify({ ...window.localStorage })).not.toContain('Contoso');
    expect(JSON.stringify({ ...window.sessionStorage })).not.toContain('Contoso');
    expect(console).not.toHaveBeenCalled();
  });

  it('search_NoMatch_SaysSoAndEscapeGoesBackToTheList', async () => {
    // Arrange
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } },
      'GET /api/runs/search?q=Fabrikam': { status: 200, body: { items: [] } },
    });
    const page = await renderAt('/activity');
    const input = page.querySelector('input[type="search"]') as HTMLInputElement;

    // Act
    await type(input, 'Fabrikam');
    await wait(350);

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('No title matches “Fabrikam”.');
    await press('Escape', input);
    expect(page.querySelectorAll('.act-run')).toHaveLength(1);
  });

  it('search_FailedSearch_OffersTryAgain', async () => {
    // Arrange
    let answers = 0;
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [], next: null } },
      'GET /api/runs/search?q=Contoso': () => (answers++ === 0 ? { status: 500 } : { status: 200, body: { items: [] } }),
    });
    const page = await renderAt('/activity');
    await type(page.querySelector('input[type="search"]') as HTMLInputElement, 'Contoso');
    await wait(350);
    expect(page.querySelector('[role="alert"] b')?.textContent).toBe('Could not search the activity.');

    // Act
    await click(button(page, 'Try again'));
    await wait(350);

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('No title matches “Contoso”.');
  });

  // Added in the review: a flow that was deleted keeps its name on its runs, without a link to a page that is gone.
  it('render_RunOfAFlowThatIsGone_NamesItWithoutALink', async () => {
    // Arrange
    server({
      'GET /api/flows': { status: 200, body: { flows: [{ id: otherFlowId, name: 'Fabrikam to Clients' }] } },
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry(), quietEntry({ hourStart: '2026-12-10T07:00:00Z', lastRunAt: '2026-12-10T07:58:00Z' })], next: null } },
    });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelectorAll('a.act-flow')).toHaveLength(0);
    expect([...page.querySelectorAll('.act-flow')].map((element) => element.textContent)).toEqual(['Contoso to Clients', 'Contoso to Clients']);
  });

  // Added in the review: a read of the first page in the background that ends while older runs load would replace the
  // list under the cursor of the older page, and the older page would leave a gap.
  it('olderRuns_FirstPageReadAgainWhileOlderRunsLoad_KeepsTheListTheOlderPageContinues', async () => {
    // Arrange
    let releaseOlder: (answer: Answer) => void = () => undefined;
    const newest = runEntry({ id: '00000000-0000-0000-0000-000000000209', startedAt: '2026-12-10T09:58:00Z' });
    let firstPage = { entries: [runEntry()], next: '2026-12-10T09:40:00Z' };
    server({
      [`GET ${listAddress}`]: () => ({ status: 200, body: firstPage }),
      [`GET /api/runs?before=${encodeURIComponent('2026-12-10T09:40:00Z')}&limit=50`]: () => new Promise<Answer>((resolve) => (releaseOlder = resolve)),
    });
    const page = await renderAt('/activity');
    await click(button(page, 'Older runs'));
    firstPage = { entries: [newest], next: '2026-12-10T09:58:00Z' };

    // Act
    await act(async () => document.dispatchEvent(new Event('visibilitychange')));
    await settle();
    releaseOlder({ status: 200, body: { entries: [runEntry({ id: olderRunId, startedAt: '2026-12-10T07:00:00Z' })], next: null } });
    await settle();

    // Assert
    expect([...page.querySelectorAll('.act-run')].map((row) => row.getAttribute('data-run-id'))).toEqual([runId, olderRunId]);
  });

  // Added in the review: the answer to an earlier text that comes after the answer to the later one is dropped.
  it('search_AnswerToAnEarlierTextComingLate_IsDropped', async () => {
    // Arrange
    let releaseEarlier: (answer: Answer) => void = () => undefined;
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [], next: null } },
      'GET /api/runs/search?q=Con': () => new Promise<Answer>((resolve) => (releaseEarlier = resolve)),
      'GET /api/runs/search?q=Contoso': { status: 200, body: { items: [] } },
    });
    const page = await renderAt('/activity');
    const input = page.querySelector('input[type="search"]') as HTMLInputElement;
    await type(input, 'Con');
    await wait(350);

    // Act
    await type(input, 'Contoso');
    await wait(350);
    releaseEarlier({ status: 200, body: { items: [{ flowId, flowName: 'Contoso to Clients', item: item() }] } });
    await settle();

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('No title matches “Contoso”.');
    expect(page.querySelectorAll('.act-group')).toHaveLength(0);
  });

  // Added in the review: a run in progress has not ended, so it does not say "No changes".
  it('render_RunInProgressWithoutChangesYet_DoesNotSayNoChanges', async () => {
    // Arrange
    server({ [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry({ outcome: 'running', durationMilliseconds: null, counts: counts({ read: 3 }) })], next: null } } });

    // Act
    const page = await renderAt('/activity');

    // Assert
    expect(page.querySelector('.act-run .badge')?.textContent).toBe('Running');
    expect(page.querySelector('.act-nochange')).toBeNull();
  });

  // Added in the review: a title or location without its value after the change reads "not kept", never empty.
  it('showItems_TitleAndLocationWhoseNewValueWasNotKept_ReadNotKept', async () => {
    // Arrange
    const notKept = item({
      action: 'updated',
      title: null,
      fields: [
        { field: 'title', before: 'Contoso review', after: null, beforeKept: true },
        { field: 'location', before: 'Room 1', after: null, beforeKept: true },
      ],
    });
    server({
      [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry()], next: null } },
      [`GET /api/runs/${runId}`]: { status: 200, body: runWithItems([notKept]) },
    });
    const page = await renderAt('/activity');

    // Act
    await click(button(page, 'Show items'));

    // Assert
    expect(sentences(page)).toEqual(['An event: location changed']);
    const values = [...page.querySelectorAll('.act-field dd')].map((element) => element.textContent);
    expect(values).toHaveLength(2);
    for (const value of values) {
      expect(value).toContain('not kept');
      expect(value).not.toContain('none');
    }
  });

  it('poll_RunInProgress_ReadsTheFirstPageAgainAfterFiveSeconds', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    server({ [`GET ${listAddress}`]: { status: 200, body: { entries: [runEntry({ outcome: 'running', durationMilliseconds: null })], next: null } } });
    await renderAt('/activity');
    const before = requested().filter((address) => address === listAddress).length;

    // Act
    await act(async () => vi.advanceTimersByTime(5000));
    await settle();

    // Assert
    expect(requested().filter((address) => address === listAddress).length).toBe(before + 1);
  });
});
