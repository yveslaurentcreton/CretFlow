import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Connection } from '../../api/connections';
import type { Flow, FlowSummary, TemplateSettings } from '../../api/flows';
import { Flows } from './Flows';
import { needsAttention } from './parts';

// The flows screens against a fake API: fetch is replaced and answers per "METHOD /path", as in the connections tests.

type Answer = { status: number; body?: unknown };
type Route = Answer | ((body: unknown) => Answer) | (() => Promise<Answer>);

const contosoId = '00000000-0000-0000-0000-000000000011';
const fabrikamId = '00000000-0000-0000-0000-000000000012';
const northwindId = '00000000-0000-0000-0000-000000000013';
const googleId = '00000000-0000-0000-0000-000000000021';
const flowId = '00000000-0000-0000-0000-000000000041';
const otherFlowId = '00000000-0000-0000-0000-000000000042';
const tenantId = '00000000-0000-0000-0000-0000000000a1';
const clientId = '00000000-0000-0000-0000-0000000000b1';

const inactive: Answer = {
  status: 503,
  body: { title: 'This CretFlow instance is not active.', detail: 'Another instance holds the lease.', reason: 'instanceNotActive' },
};

const defaults: TemplateSettings = {
  daysBack: 7,
  daysAhead: 120,
  intervalMinutes: 2,
  detailLevel: 'titleTimeLocation',
  marks: { unanswered: '[?]', tentative: '[~]', declined: '[x]' },
  mirrorDeclined: false,
  privateAppointments: 'mask',
  reminders: 'none',
  markerEnabled: true,
  markerDelayMinutes: 30,
  guard: { minimum: 20, percent: 25 },
};

// The node types as GET /api/node-types declares them: the ranges the form's texts name come from here.
const integer = (minimum: number, maximum: number) => ({ type: 'integer', minimum, maximum });
const mark = { type: 'string', minLength: 1, maxLength: 8 };
function nodeTypes(trigger: Record<string, unknown> = {}) {
  return {
    nodeTypes: [
      {
        key: 'microsoft365.calendar.changes',
        settingsSchema: { type: 'object', properties: { daysBack: integer(0, 90), daysAhead: integer(1, 365), intervalMinutes: integer(1, 1440), ...trigger } },
      },
      { key: 'calendar.shape', settingsSchema: { type: 'object', properties: { marks: { type: 'object', properties: { unanswered: mark, tentative: mark, declined: mark } } } } },
      { key: 'google.calendar.mirror', settingsSchema: { type: 'object', properties: { markerDelayMinutes: integer(5, 1440) } } },
    ],
  };
}

function connection(overrides: Partial<Connection> = {}): Connection {
  return {
    id: contosoId,
    provider: 'microsoft365',
    label: 'Contoso',
    providerSettings: { clientId, tenantId, shape: 'web', calendarAccess: null, redirectChoice: 'public' },
    accountName: 'mirror@contoso.example.com',
    state: 'connected',
    reason: null,
    providerCode: null,
    secretSet: true,
    secretExpiresOn: null,
    warning: null,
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

const contoso = connection();
const fabrikam = connection({ id: fabrikamId, label: 'Fabrikam', accountName: 'mirror@fabrikam.example.com', usedBy: [{ id: otherFlowId, name: 'Fabrikam to Clients' }] });
const northwind = connection({ id: northwindId, label: 'Northwind Traders', accountName: 'mirror@northwind.example.com', state: 'reauthorizationRequired', reason: 'grantRejected' });
const google = connection({
  id: googleId,
  provider: 'google',
  label: 'Personal Google',
  providerSettings: { clientId, tenantId: null, shape: null, calendarAccess: 'created', redirectChoice: 'public' },
  accountName: 'alex@example.com',
  targetCalendarId: 'clients-calendar',
  targetCalendarName: 'Clients',
});

function summary(overrides: Partial<FlowSummary> = {}): FlowSummary {
  return {
    id: flowId,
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

function flow(overrides: Partial<Flow> = {}): Flow {
  return {
    ...summary(),
    connectionsFixed: false,
    id: flowId,
    name: 'Contoso to Clients',
    state: 'active',
    pauseReason: null,
    pausedAt: null,
    version: 7,
    definition: {
      nodes: [
        { id: 'source', type: 'microsoft365.calendar.changes', connectionId: contosoId, settings: { daysBack: 7, daysAhead: 120, intervalMinutes: 2 }, position: { x: 0, y: 0 } },
        {
          id: 'shape',
          type: 'calendar.shape',
          connectionId: null,
          settings: { detailLevel: 'titleTimeLocation', marks: { unanswered: '[?]', tentative: '[~]', declined: '[x]' }, mirrorDeclined: false, privateAppointments: 'mask' },
          position: { x: 240, y: 0 },
        },
        {
          id: 'target',
          type: 'google.calendar.mirror',
          connectionId: googleId,
          settings: { calendarId: 'clients-calendar', calendarName: 'Clients', reminders: 'none', markerEnabled: true, markerDelayMinutes: 30 },
          position: { x: 480, y: 0 },
        },
      ],
      edges: [
        { from: 'source', to: 'shape' },
        { from: 'shape', to: 'target' },
      ],
      settings: { guard: { minimum: 20, percent: 25 } },
    },
    definitionSavedAt: '2026-12-09T08:00:00Z',
    createdAt: '2026-12-01T08:00:00Z',
    lastRunAt: '2026-12-10T09:58:00Z',
    lastSuccessAt: '2026-12-10T09:58:00Z',
    nextDueAt: '2026-12-10T10:00:00Z',
    lastRebaselineAt: '2026-12-10T03:00:00Z',
    nextRebaselineAt: '2026-12-11T03:00:00Z',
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
    const route = routes[key];
    const body: unknown = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined;
    const answer = typeof route === 'function' ? await route(body) : (route ?? { status: 404 });
    return new Response(answer.body === undefined ? null : JSON.stringify(answer.body), { status: answer.status });
  });
  vi.stubGlobal('fetch', fetchMock);
}

// A flow page's three reads, and the list's. The flow answers its line's fields as well (S-054); the line's values win,
// as they did when the page read them from the list.
function flowServer(detail: Flow, line: FlowSummary, extra: Record<string, Route> = {}) {
  server({
    [`GET /api/flows/${flowId}`]: { status: 200, body: { ...detail, ...line } },
    'GET /api/flows': { status: 200, body: { flows: [line] } },
    'GET /api/connections': { status: 200, body: { connections: [contoso, fabrikam, northwind, google] } },
    'GET /api/node-types': { status: 200, body: nodeTypes() },
    ...extra,
  });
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
  container.className = 'content';
  document.body.append(container);
  root = createRoot(container);
  sessionEnded = vi.fn<() => void>();
  await act(async () => root?.render(<Flows onSessionEnded={sessionEnded} />));
  await settle();
  return container;
}

function button(scope: ParentNode, text: string): HTMLButtonElement | HTMLAnchorElement {
  const found = [...scope.querySelectorAll<HTMLButtonElement | HTMLAnchorElement>('button, a.btn')].find((candidate) => candidate.textContent?.trim() === text);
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

// The radio of a connection, found by its label in a group named by its legend.
function choice(scope: ParentNode, legend: string, label: string): HTMLInputElement {
  const group = [...scope.querySelectorAll('fieldset')].find((candidate) => candidate.querySelector(':scope > legend')?.textContent === legend);
  const option = [...(group?.querySelectorAll('label') ?? [])].find((candidate) => candidate.querySelector('b')?.textContent === label);
  const input = option?.querySelector('input');
  if (!(input instanceof HTMLInputElement)) {
    throw new Error(`No choice "${label}" in "${legend}".`);
  }

  return input;
}

function errorOf(input: HTMLElement): string | undefined {
  const ids = input.getAttribute('aria-describedby')?.split(' ') ?? [];
  return ids.map((id) => document.getElementById(id)).find((element) => element?.getAttribute('role') === 'alert')?.textContent ?? undefined;
}

function groupErrorOf(scope: ParentNode, legend: string): string | undefined {
  const group = [...scope.querySelectorAll('fieldset')].find((candidate) => candidate.querySelector(':scope > legend')?.textContent === legend);
  return group === undefined ? undefined : errorOf(group);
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

async function submit(form: HTMLFormElement) {
  await act(async () => form.requestSubmit());
  await settle();
}

beforeEach(() => {
  vi.setSystemTime(new Date('2026-12-10T10:00:00Z'));
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
  document.cookie = 'XSRF-TOKEN=example-token';
});

afterEach(() => {
  act(() => root?.unmount());
  container?.remove();
  root = undefined;
  document.body.innerHTML = '';
  vi.useRealTimers();
});

describe('Flows list', () => {
  it('render_LateFlowWithUnansweredInvitations_ShowsLateAndTheCountOnALinkCard', async () => {
    // Arrange
    server({ 'GET /api/flows': { status: 200, body: { flows: [summary({ late: true, unansweredCount: 3 })] } } });

    // Act
    const page = await renderAt('/flows');

    // Assert
    const card = page.querySelector<HTMLAnchorElement>('a.flow-card');
    expect(card?.getAttribute('href')).toBe(`/flows/${flowId}`);
    expect(card?.querySelector('.badge')?.textContent).toBe('Late');
    expect(card?.textContent).toContain('Contoso to Clients');
    expect(card?.querySelector('.flow-route')?.textContent).toBe('ContosotoClients');
    const metrics = [...(card?.querySelectorAll('.flow-metric') ?? [])].map((metric) => metric.textContent);
    expect(metrics).toEqual(['Last check09:58', 'Last change09:40', 'Mirrored events184', 'Unanswered invitations3']);
  });

  it('render_PausedAndRunningFlows_ShowsTheReasonInWordsAndTheProgress', async () => {
    // Arrange
    server({
      'GET /api/flows': {
        status: 200,
        body: {
          flows: [
            summary({ state: 'paused', pauseReason: 'removalsHeld' }),
            summary({ id: otherFlowId, name: 'Fabrikam to Clients', running: true, progress: { read: 40, applied: 12, total: 40 } }),
            summary({ id: '00000000-0000-0000-0000-000000000043', name: 'Northwind to Clients', state: 'disabled' }),
            summary({ id: '00000000-0000-0000-0000-000000000044', name: 'Old flow', state: 'deleting' }),
          ],
        },
      },
    });

    // Act
    const page = await renderAt('/flows');

    // Assert
    const cards = [...page.querySelectorAll('a.flow-card')];
    expect(cards.map((card) => card.querySelector('.badge')?.textContent)).toEqual(['Paused: waiting for confirmation', 'Running (12 of 40)', 'Disabled', 'Deleting: 186 events left']);
    expect(cards[0].textContent?.match(/Paused/g)).toHaveLength(1);
  });

  it('render_NoFlows_ShowsTheEmptyTextWithNewFlow', async () => {
    // Arrange
    server({ 'GET /api/flows': { status: 200, body: { flows: [] } } });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect(page.querySelector('.empty p')?.textContent).toBe('No flows yet. Add a Microsoft 365 and a Google connection, then create a flow from the template.');
    expect(button(page, 'New flow').getAttribute('href')).toBe('/flows/new');
  });

  it('render_Loading_ShowsAQuietLoadingLine', async () => {
    // Arrange
    server({ 'GET /api/flows': () => new Promise<Answer>(() => {}) });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect(page.querySelector('[role="status"]')?.textContent).toBe('Loading the flows…');
    expect(page.querySelector('h1')?.textContent).toBe('Flows');
  });

  it('render_InstanceNotActive_ShowsTheProblemAndTryAgainReadsAgain', async () => {
    // Arrange
    server({ 'GET /api/flows': inactive });
    const page = await renderAt('/flows');
    const alert = page.querySelector('[role="alert"]');
    expect(alert?.textContent).toContain('This CretFlow instance is not active.');
    expect(alert?.textContent).toContain('Another instance holds the lease.');
    routes['GET /api/flows'] = { status: 200, body: { flows: [summary()] } };

    // Act
    await click(button(page, 'Try again'));

    // Assert
    expect(page.querySelectorAll('a.flow-card')).toHaveLength(1);
  });

  it('render_NoAnswer_ShowsCouldNotLoadWithTryAgain', async () => {
    // Arrange
    server({ 'GET /api/flows': { status: 500 } });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect(page.querySelector('[role="alert"] b')?.textContent).toBe('Could not load the flows.');
    expect(button(page, 'Try again')).toBeDefined();
  });

  it('render_SessionEnded_CallsOnSessionEnded', async () => {
    // Arrange
    server({ 'GET /api/flows': { status: 401 } });

    // Act
    await renderAt('/flows');

    // Assert
    expect(sessionEnded).toHaveBeenCalled();
  });

  it('poll_RunInProgress_ReadsEveryFiveSecondsAndOtherwiseEveryThirty', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    let running = true;
    server({ 'GET /api/flows': () => ({ status: 200, body: { flows: [summary({ running, progress: running ? { read: 3, applied: 1, total: 3 } : null })] } }) });
    await renderAt('/flows');
    expect(calls('GET /api/flows')).toHaveLength(1);

    // Act: a run in progress
    running = false;
    await act(async () => vi.advanceTimersByTime(5000));
    await settle();

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(2);

    // Act: no run any more
    await act(async () => vi.advanceTimersByTime(29000));
    await settle();
    expect(calls('GET /api/flows')).toHaveLength(2);
    await act(async () => vi.advanceTimersByTime(1000));
    await settle();

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(3);
  });

  it('poll_PageHidden_ReadsNothingUntilItIsVisibleAgain', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    let visibility: DocumentVisibilityState = 'visible';
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => visibility });
    server({ 'GET /api/flows': { status: 200, body: { flows: [summary()] } } });
    await renderAt('/flows');
    visibility = 'hidden';

    // Act
    await act(async () => vi.advanceTimersByTime(60000));
    await settle();
    expect(calls('GET /api/flows')).toHaveLength(1);
    visibility = 'visible';
    await act(async () => document.dispatchEvent(new Event('visibilitychange')));
    await settle();

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(2);
  });

  it('render_ActiveFlowsWithoutASuccessfulCheck_DoNotSayHealthy', async () => {
    // Arrange
    server({
      'GET /api/flows': {
        status: 200,
        body: {
          flows: [
            summary({ lastRunAt: null, lastSuccessAt: null, lastChangeAt: null, lastRebaselineAt: null, mirroredCount: 0, unansweredCount: 0 }),
            summary({ id: otherFlowId, name: 'Fabrikam to Clients', lastRunAt: '2026-12-10T09:58:00Z', lastSuccessAt: null }),
          ],
        },
      },
    });

    // Act
    const page = await renderAt('/flows');

    // Assert
    const badges = [...page.querySelectorAll('a.flow-card .badge')].map((badge) => badge.textContent);
    expect(badges).toEqual(['Not checked yet', 'No successful check yet']);
  });

  it('poll_PageShownAgainWhileAReadIsUnderWay_SendsNoSecondRead', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    let answer: (value: Answer) => void = () => {};
    server({ 'GET /api/flows': { status: 200, body: { flows: [summary()] } } });
    await renderAt('/flows');
    routes['GET /api/flows'] = () => new Promise<Answer>((resolve) => (answer = resolve));
    await act(async () => vi.advanceTimersByTime(30000));
    await settle();
    expect(calls('GET /api/flows')).toHaveLength(2);

    // Act
    await act(async () => document.dispatchEvent(new Event('visibilitychange')));
    await settle();

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(2);
    await act(async () => answer({ status: 200, body: { flows: [summary({ late: true })] } }));
    await settle();
    expect(document.querySelector('a.flow-card .badge')?.textContent).toBe('Late');
  });

  it('poll_ListLeft_ReadsNothingMore', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    server({ 'GET /api/flows': { status: 200, body: { flows: [summary({ running: true })] } } });
    await renderAt('/flows');

    // Act
    act(() => root?.unmount());
    root = undefined;
    await act(async () => vi.advanceTimersByTime(60000));
    await act(async () => document.dispatchEvent(new Event('visibilitychange')));

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(1);
  });

  it('poll_ReadFails_KeepsTheListOnScreen', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    server({ 'GET /api/flows': { status: 200, body: { flows: [summary()] } } });
    const page = await renderAt('/flows');
    routes['GET /api/flows'] = { status: 500 };

    // Act
    await act(async () => vi.advanceTimersByTime(30000));
    await settle();

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(2);
    expect(page.querySelectorAll('a.flow-card')).toHaveLength(1);
    expect(page.querySelector('[role="alert"]')).toBeNull();
  });
});

describe('Template form', () => {
  function templateServer(connections: Connection[], extra: Record<string, Route> = {}) {
    server({
      'GET /api/flow-templates': { status: 200, body: { templates: [{ key: 'calendarMirror', name: 'Mirror a Microsoft 365 calendar to Google', nodeTypes: [], defaults }] } },
      'GET /api/connections': { status: 200, body: { connections } },
      'GET /api/node-types': { status: 200, body: nodeTypes() },
      ...extra,
    });
  }

  it('create_FromTheTemplate_SendsTheThreeNodesSettingsAndOpensTheFlowDisabled', async () => {
    // Arrange
    templateServer([contoso, google], {
      'POST /api/flows': { status: 201, body: { id: flowId, name: 'Contoso → Clients', state: 'disabled', version: 1 } },
      [`GET /api/flows/${flowId}`]: { status: 200, body: flow({ name: 'Contoso → Clients', state: 'disabled', version: 1, lastRunAt: null, lastRebaselineAt: null, nextDueAt: null }) },
      'GET /api/flows': { status: 200, body: { flows: [summary({ name: 'Contoso → Clients', state: 'disabled', lastRunAt: null, lastRebaselineAt: null })] } },
    });
    const page = await renderAt('/flows/new');
    expect(document.activeElement).toBe(field(page, 'Name'));
    expect(field(page, 'Name').value).toBe('Contoso → Clients');
    await type(field(page, 'Days ahead'), '90');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(calls('POST /api/flows')).toEqual([
      {
        template: 'calendarMirror',
        name: 'Contoso → Clients',
        sourceConnectionId: contosoId,
        targetConnectionId: googleId,
        settings: { ...defaults, daysAhead: 90 },
      },
    ]);
    expect(window.location.pathname).toBe(`/flows/${flowId}`);
    expect(window.location.search).toBe('');
    expect(page.querySelector('h1')?.textContent).toBe('Contoso → Clients');
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Disabled');
    expect(page.querySelector('.switch')?.getAttribute('aria-pressed')).toBe('false');
    expect(page.querySelector('.flow-notice')?.textContent).toContain('Flow created.');
    expect(document.activeElement).toBe(page.querySelector('h1'));
  });

  it('render_SourceUsedByAFlowOrSetAside_IsDisabledWithTheFlowsNameOrTheReason', async () => {
    // Arrange
    templateServer([contoso, fabrikam, northwind, google]);

    // Act
    const page = await renderAt('/flows/new');

    // Assert
    const used = choice(page, 'Microsoft 365 connection', 'Fabrikam');
    expect(used.disabled).toBe(true);
    expect(used.closest('label')?.textContent).toContain('Used by Fabrikam to Clients');
    const setAside = choice(page, 'Microsoft 365 connection', 'Northwind Traders');
    expect(setAside.disabled).toBe(true);
    expect(setAside.closest('label')?.textContent).toContain('Needs re-authorization first');
    expect(choice(page, 'Microsoft 365 connection', 'Contoso').disabled).toBe(false);
    expect(choice(page, 'Google connection', 'Personal Google').closest('label')?.textContent).toContain('Target calendar: Clients');
  });

  it('create_ProblemsForDaysAheadAndInterval_ShowsEachAtItsField', async () => {
    // Arrange
    templateServer([contoso, google], {
      'POST /api/flows': {
        status: 400,
        body: {
          title: "The flow's settings are not valid.",
          errors: { 'settings.daysAhead': ['daysAhead is from 1 to 365.'], 'settings.intervalMinutes': ['intervalMinutes is from 1 to 1440.'] },
          problems: [
            { field: 'settings.daysAhead', code: 'outOfRange', message: 'daysAhead is from 1 to 365.' },
            { field: 'settings.intervalMinutes', code: 'outOfRange', message: 'intervalMinutes is from 1 to 1440.' },
          ],
        },
      },
    });
    const page = await renderAt('/flows/new');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(errorOf(field(page, 'Days ahead'))).toBe('Enter a whole number of days from 1 to 365.');
    expect(errorOf(field(page, 'Check for changes every'))).toBe('Enter a whole number of minutes from 1 to 1440.');
    expect(errorOf(field(page, 'Days back'))).toBeUndefined();
    expect(page.querySelector('.flow-summary')?.textContent).toContain('2 fields need your attention.');
    expect(document.activeElement).toBe(field(page, 'Days ahead'));
  });

  it('create_OwnChecks_RefuseANameAndAMarkBeforeSending', async () => {
    // Arrange
    templateServer([contoso, google]);
    const page = await renderAt('/flows/new');
    await type(field(page, 'Name'), '   ');
    await type(field(page, 'Tentative'), '');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(calls('POST /api/flows')).toEqual([]);
    expect(errorOf(field(page, 'Name'))).toBe('Enter a name.');
    expect(errorOf(field(page, 'Tentative'))).toBe('Enter a mark of 1 to 8 characters on one line.');
    expect(document.activeElement).toBe(field(page, 'Name'));
  });

  it('create_SourceInUse_NamesTheOtherFlowAtTheConnection', async () => {
    // Arrange
    templateServer([contoso, google], {
      'POST /api/flows': { status: 409, body: { title: 'x', reason: 'sourceInUse', flowId: otherFlowId, flowName: 'Contoso mirror' } },
    });
    const page = await renderAt('/flows/new');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(groupErrorOf(page, 'Microsoft 365 connection')).toBe('Contoso mirror already mirrors this connection. A Microsoft 365 connection feeds one flow.');
  });

  it('create_PendingSourceNeedsAuthorization_SaysToFinishConnectingIt', async () => {
    // Arrange
    const pending = connection({ state: 'pending', accountName: null });
    templateServer([pending, google], {
      'POST /api/flows': { status: 409, body: { reason: 'reauthorizationRequired', connectionId: contosoId, scopes: ['Calendars.ReadBasic'] } },
    });
    const page = await renderAt('/flows/new');
    await click(choice(page, 'Microsoft 365 connection', 'Contoso'));
    await click(choice(page, 'Google connection', 'Personal Google'));

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(groupErrorOf(page, 'Microsoft 365 connection')).toBe('Finish connecting Contoso first.');
  });

  // S-056: a connection whose wizard was closed before the sign-in stays pending. When it is the only one of its kind,
  // the form says that its sign-in must be finished and links to it, rather than only asking to choose a connection.
  it('render_OnlyConnectionOfEachKindPending_SaysItsSignInMustBeFinishedAndLinksToIt', async () => {
    // Arrange
    const pendingSource = connection({ state: 'pending', accountName: null });
    const pendingTarget = { ...google, state: 'pending' as const, accountName: null, targetCalendarId: null, targetCalendarName: null };
    templateServer([pendingSource, pendingTarget]);

    // Act
    const page = await renderAt('/flows/new');
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    const groups = [...page.querySelectorAll<HTMLFieldSetElement>('.flow-connections fieldset')];
    expect(groups.map((group) => group.querySelector('.flow-choice-hint')?.textContent)).toEqual([
      'Contoso cannot be chosen until its sign-in is finished. Finish it on the Connections page.',
      'Personal Google cannot be chosen until its sign-in is finished. Finish it on the Connections page.',
    ]);
    expect(groups.map((group) => group.querySelector('.flow-choice-hint a')?.getAttribute('href'))).toEqual([`/connections/${contosoId}`, `/connections/${googleId}`]);
    expect(groupErrorOf(page, 'Microsoft 365 connection')).toBe('Choose the Microsoft 365 connection to mirror.');
  });

  it('render_APendingConnectionBesideOneThatCanBeChosen_AddsNoHint', async () => {
    // Arrange
    const pendingSource = connection({ id: '00000000-0000-0000-0000-000000000015', label: 'Fabrikam', state: 'pending', accountName: null });
    templateServer([contoso, pendingSource, google]);

    // Act
    const page = await renderAt('/flows/new');

    // Assert
    expect(page.querySelector('.flow-choice-hint')).toBeNull();
  });

  it('create_FullDetailWithoutCalendarsRead_ShowsTheReauthorizeNotice', async () => {
    // Arrange
    templateServer([contoso, google], {
      'POST /api/flows': { status: 409, body: { reason: 'reauthorizationRequired', connectionId: contosoId, scopes: ['https://graph.microsoft.com/Calendars.Read'] } },
    });
    const page = await renderAt('/flows/new');
    await click(page.querySelector('input[value="full"]') as HTMLInputElement);

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    const notice = page.querySelector('.flow-notice');
    expect(notice?.textContent).toContain('Contoso must be re-authorized for Calendars.Read before a flow can mirror it with the detail level Full.');
    expect(button(notice as HTMLElement, 'Re-authorize').getAttribute('href')).toBe(`/connections/${contosoId}?reauthorize=1&calendarDetail=full`);
    expect(document.activeElement).toBe(notice);
  });

  it('create_NoTargetCalendar_SaysSoAtTheGoogleConnection', async () => {
    // Arrange
    templateServer([contoso, google], {
      'POST /api/flows': { status: 400, body: { title: 'x', reason: 'noTargetCalendar', connectionId: googleId } },
    });
    const page = await renderAt('/flows/new');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(groupErrorOf(page, 'Google connection')).toBe('Personal Google has no target calendar yet. Choose one on the Connections page first.');
  });

  it('create_InstanceNotActive_ShowsTheNoticeAndKeepsTheValuesForTryAgain', async () => {
    // Arrange
    templateServer([contoso, google], { 'POST /api/flows': inactive });
    const page = await renderAt('/flows/new');
    await type(field(page, 'Name'), 'Contoso calendar');
    await submit(page.querySelector('form') as HTMLFormElement);
    expect(page.querySelector('form')).toBeNull();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Another instance holds the lease.');
    routes['POST /api/flows'] = { status: 201, body: { id: flowId, name: 'Contoso calendar', state: 'disabled', version: 1 } };

    // Act
    await click(button(page, 'Try again'));

    // Assert
    expect((calls('POST /api/flows')[1] as { name: string }).name).toBe('Contoso calendar');
  });

  it('create_NoAnswer_SaysCouldNotSaveAndKeepsTheValues', async () => {
    // Arrange
    templateServer([contoso, google], { 'POST /api/flows': { status: 500 } });
    const page = await renderAt('/flows/new');
    await type(field(page, 'Name'), 'Contoso calendar');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(page.querySelector('[role="alert"] b')?.textContent).toBe('Could not save.');
    expect(field(page, 'Name').value).toBe('Contoso calendar');
  });

  it('create_RangesFromTheNodeTypes_NameTheDeclaredRangeAndRefuseBeforeSending', async () => {
    // Arrange
    templateServer([contoso, google], { 'GET /api/node-types': { status: 200, body: nodeTypes({ daysAhead: integer(1, 200) }) } });
    const page = await renderAt('/flows/new');
    await type(field(page, 'Days ahead'), '250');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(calls('POST /api/flows')).toEqual([]);
    expect(errorOf(field(page, 'Days ahead'))).toBe('Enter a whole number of days from 1 to 200.');
  });

  it('create_RangeNotDeclared_SendsAndShowsTheServersWordsAtTheField', async () => {
    // Arrange
    templateServer([contoso, google], {
      'POST /api/flows': {
        status: 400,
        body: {
          errors: { 'settings.guard.minimum': ['x'] },
          problems: [{ field: 'settings.guard.minimum', code: 'outOfRange', message: 'settings.guard.minimum is from 1 to 10000.' }],
        },
      },
    });
    const page = await renderAt('/flows/new');
    await type(field(page, 'and at least'), '20000');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect((calls('POST /api/flows')[0] as { settings: TemplateSettings }).settings.guard.minimum).toBe(20000);
    expect(errorOf(field(page, 'and at least'))).toBe('settings.guard.minimum is from 1 to 10000.');
  });

  it('create_NodeTypesUnreadable_ChecksWholeNumbersWithoutARange', async () => {
    // Arrange
    templateServer([contoso, google], { 'GET /api/node-types': { status: 500 } });
    const page = await renderAt('/flows/new');
    await type(field(page, 'Days ahead'), 'soon');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(calls('POST /api/flows')).toEqual([]);
    expect(errorOf(field(page, 'Days ahead'))).toBe('Enter a whole number of days.');
  });

  it('create_ClickedTwiceWhileSending_SendsOnce', async () => {
    // Arrange
    let answer: (value: Answer) => void = () => {};
    templateServer([contoso, google], { 'POST /api/flows': () => new Promise<Answer>((resolve) => (answer = resolve)) });
    const page = await renderAt('/flows/new');
    const form = page.querySelector('form') as HTMLFormElement;

    // Act
    await submit(form);
    await submit(form);

    // Assert
    expect(calls('POST /api/flows')).toHaveLength(1);
    await act(async () => answer({ status: 500 }));
    await settle();
  });
});

describe('Flow page', () => {
  it('render_ActiveFlow_ShowsFactsWithTheLastRebaseline', async () => {
    // Arrange
    flowServer(flow(), summary());

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Contoso to Clients');
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Healthy');
    expect(page.querySelector('.switch')?.getAttribute('aria-pressed')).toBe('true');
    const facts = page.querySelector('.flow-facts')?.textContent ?? '';
    expect(facts).toContain('Last re-baseline: 03:00');
    expect(facts).toContain('7 days back, 120 days ahead, checked every 2 min');
    expect(facts).toContain('Mirrored events184');
    expect(field(page, 'Days ahead').value).toBe('120');
  });

  it('render_FlowPage_LinksToTheFlowsActivity', async () => {
    // Arrange
    flowServer(flow(), summary());

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    expect(page.querySelector('.flow-facts-link')?.getAttribute('href')).toBe(`/activity?flow=${flowId}`);
  });

  it('runNow_RunInProgress_SaysSoAndSendsNoRequest', async () => {
    // Arrange
    flowServer(flow(), summary({ running: true, progress: { read: 10, applied: 4, total: 10 } }), { [`POST /api/flows/${flowId}/run`]: { status: 202, body: { startedAt: '2026-12-10T10:00:00Z' } } });
    const page = await renderAt(`/flows/${flowId}`);
    const run = button(page, 'Run now');

    // Act
    await click(run);

    // Assert
    expect(calls(`POST /api/flows/${flowId}/run`)).toEqual([]);
    expect(run.getAttribute('aria-disabled')).toBe('true');
    expect(document.getElementById(run.getAttribute('aria-describedby') ?? '')?.textContent).toBe('A run is in progress');
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Running (4 of 10)');
  });

  it('runNow_AnsweredRunInProgress_ShowsTheSameText', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/run`]: { status: 409, body: { reason: 'runInProgress' } } });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page, 'Run now'));

    // Assert
    expect(page.querySelector('.flow-notice b')?.textContent).toBe('A run is in progress');
    expect(button(page, 'Run now').getAttribute('aria-disabled')).toBe('true');
  });

  it('runNow_NoFreeSlot_ShowsItsTextAndLeavesTheButtonUsable', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/run`]: { status: 409, body: { reason: 'noFreeSlot' } } });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page, 'Run now'));

    // Assert
    expect(page.querySelector('.flow-notice')?.textContent).toBe('Too many flows are running right now. Try again in a minute.');
    expect(button(page, 'Run now').getAttribute('aria-disabled')).toBe('false');
    await click(button(page, 'Run now'));
    expect(calls(`POST /api/flows/${flowId}/run`)).toHaveLength(2);
  });

  it('runNow_Started_SaysWhenAndShowsTheRunning', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/run`]: { status: 202, body: { startedAt: '2026-12-10T10:00:00Z' } } });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page, 'Run now'));

    // Assert
    expect(page.querySelector('.flow-notice')?.textContent).toMatch(/^Run started at \d\d:\d\d\.$/);
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Running');
  });

  it('runNow_FlowNotActive_SaysWhy', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/run`]: { status: 409, body: { reason: 'flowNotActive', state: 'paused' } } });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page, 'Run now'));

    // Assert
    expect(page.querySelector('.flow-notice')?.textContent).toBe('The flow is paused, so it cannot run now.');
  });

  it('switch_Disable_ShowsTheFlowDisabled', async () => {
    // Arrange
    let state: 'active' | 'disabled' = 'active';
    server({
      [`GET /api/flows/${flowId}`]: () => ({ status: 200, body: flow({ state }) }),
      'GET /api/connections': { status: 200, body: { connections: [contoso, google] } },
      [`POST /api/flows/${flowId}/disable`]: () => {
        state = 'disabled';
        return { status: 204 };
      },
    });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(page.querySelector('.switch') as HTMLButtonElement);

    // Assert
    expect(calls(`POST /api/flows/${flowId}/disable`)).toHaveLength(1);
    expect(page.querySelector('.switch')?.getAttribute('aria-pressed')).toBe('false');
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Disabled');
    expect(page.querySelector('.flow-notice')?.textContent).toContain('The flow is disabled.');
    expect(button(page, 'Run now').getAttribute('aria-disabled')).toBe('true');
  });

  it('switch_EnableWithAnInvalidDefinition_ShowsTheProblemsAtTheirFields', async () => {
    // Arrange
    flowServer(flow({ state: 'disabled' }), summary({ state: 'disabled' }), {
      [`POST /api/flows/${flowId}/enable`]: {
        status: 409,
        body: { reason: 'definitionInvalid', problems: [{ field: 'definition.nodes[0].settings.daysBack', code: 'outOfRange', message: 'x', nodeId: 'source' }] },
      },
    });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(page.querySelector('.switch') as HTMLButtonElement);

    // Assert
    expect(page.querySelector('.flow-notice b')?.textContent).toBe("The flow cannot be enabled: its settings are no longer valid.");
    expect(errorOf(field(page, 'Days back'))).toBe('Enter a whole number of days from 0 to 90.');
  });

  it('switch_FlowChanged_SaysItWasNotSwitchedWithReload', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/disable`]: { status: 409, body: { reason: 'flowChanged' } } });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(page.querySelector('.switch') as HTMLButtonElement);

    // Assert
    expect(page.querySelector('.flow-notice b')?.textContent).toBe('The flow changed at the same moment, so it was not switched. Reload and try again.');
    expect(button(page, 'Reload')).toBeDefined();
  });

  it('save_FullAnsweredReauthorizationRequired_ShowsTheNoticeLinkingToTheReauthorizationWithFull', async () => {
    // Arrange
    flowServer(flow(), summary(), {
      [`PUT /api/flows/${flowId}/definition`]: {
        status: 409,
        body: { reason: 'reauthorizationRequired', connectionId: contosoId, scopes: ['offline_access', 'https://graph.microsoft.com/Calendars.Read'] },
      },
    });
    const page = await renderAt(`/flows/${flowId}`);
    await click(page.querySelector('input[value="full"]') as HTMLInputElement);

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    const sent = calls(`PUT /api/flows/${flowId}/definition`)[0] as { expectedVersion: number; definition: { nodes: { settings: Record<string, unknown> }[] } };
    expect(sent.expectedVersion).toBe(7);
    expect(sent.definition.nodes[1].settings.detailLevel).toBe('full');
    const notice = page.querySelector('.flow-notice');
    expect(notice?.textContent).toContain('Contoso must be re-authorized for Calendars.Read before this can be saved. The flow keeps running with its current settings.');
    expect(button(notice as HTMLElement, 'Re-authorize').getAttribute('href')).toBe(`/connections/${contosoId}?reauthorize=1&calendarDetail=full`);
  });

  it('save_ProblemsForDaysAheadAndInterval_ShowsEachAtItsField', async () => {
    // Arrange
    flowServer(flow(), summary(), {
      [`PUT /api/flows/${flowId}/definition`]: {
        status: 400,
        body: {
          errors: { 'definition.nodes[0].settings.daysAhead': ['x'], 'definition.nodes[0].settings.intervalMinutes': ['y'] },
          problems: [
            { field: 'definition.nodes[0].settings.daysAhead', code: 'outOfRange', message: 'x', nodeId: 'source' },
            { field: 'definition.nodes[0].settings.intervalMinutes', code: 'outOfRange', message: 'y', nodeId: 'source' },
          ],
        },
      },
    });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days ahead'), '300');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(errorOf(field(page, 'Days ahead'))).toBe('Enter a whole number of days from 1 to 365.');
    expect(errorOf(field(page, 'Check for changes every'))).toBe('Enter a whole number of minutes from 1 to 1440.');
  });

  it('save_SourceInUse_NamesTheOtherFlow', async () => {
    // Arrange
    const free = connection({ id: '00000000-0000-0000-0000-000000000014', label: 'Northwind Traders' });
    server({
      [`GET /api/flows/${flowId}`]: { status: 200, body: flow() },
      'GET /api/flows': { status: 200, body: { flows: [summary()] } },
      'GET /api/connections': { status: 200, body: { connections: [contoso, free, google] } },
      [`PUT /api/flows/${flowId}/definition`]: { status: 409, body: { reason: 'sourceInUse', flowId: otherFlowId, flowName: 'Northwind mirror' } },
    });
    const page = await renderAt(`/flows/${flowId}`);
    await click(choice(page, 'Microsoft 365 connection', 'Northwind Traders'));

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(groupErrorOf(page, 'Microsoft 365 connection')).toBe('Northwind mirror already mirrors this connection. A Microsoft 365 connection feeds one flow.');
  });

  it('save_Saved_ShowsTheNewVersionAndNothingUnsaved', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`PUT /api/flows/${flowId}/definition`]: { status: 200, body: { version: 8, name: 'Contoso to Clients' } } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');
    expect(page.querySelector('.flow-form-foot [role="status"]')?.textContent).toBe('Unsaved changes');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(page.querySelector('.flow-form-foot [role="status"]')?.textContent).toBe('Saved as version 8.');
    expect(page.querySelector('.flow-head .chip')?.textContent).toBe('v8');
    expect((button(page, 'Save') as HTMLButtonElement).disabled).toBe(true);
  });

  it('save_VersionChanged_SaysTheFlowWasChangedElsewhereAndReloadReadsIt', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`PUT /api/flows/${flowId}/definition`]: { status: 409, body: { reason: 'versionChanged', version: 8 } } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');
    await submit(page.querySelector('form') as HTMLFormElement);
    expect(page.querySelector('.flow-notice b')?.textContent).toBe('The flow was changed elsewhere. Reload to see the current settings.');
    routes[`GET /api/flows/${flowId}`] = { status: 200, body: flow({ version: 8 }) };

    // Act
    await click(button(page, 'Reload'));

    // Assert
    expect(field(page, 'Days back').value).toBe('7');
    expect(page.querySelector('.flow-head .chip')?.textContent).toBe('v8');
  });

  it('save_NoAnswer_SaysCouldNotSaveAndKeepsTheValues', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`PUT /api/flows/${flowId}/definition`]: { status: 500 } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(page.querySelector('[role="alert"] b')?.textContent).toBe('Could not save.');
    expect(field(page, 'Days back').value).toBe('14');
  });

  it('save_InstanceNotActive_ShowsTheNoticeInPlaceAndKeepsTheValues', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`PUT /api/flows/${flowId}/definition`]: inactive });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');
    await submit(page.querySelector('form') as HTMLFormElement);
    expect(page.querySelector('form')).toBeNull();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('This CretFlow instance is not active.');
    routes[`PUT /api/flows/${flowId}/definition`] = { status: 200, body: { version: 8, name: 'Contoso to Clients' } };

    // Act
    await click(button(page, 'Try again'));

    // Assert
    expect((calls(`PUT /api/flows/${flowId}/definition`)[1] as { definition: { nodes: { settings: { daysBack?: number } }[] } }).definition.nodes[0].settings.daysBack).toBe(14);
    expect(page.querySelector('.flow-form-foot [role="status"]')?.textContent).toBe('Saved as version 8.');
    expect(field(page, 'Days back').value).toBe('14');
  });

  it('render_Paused_ShowsTheReasonAndTheActionThatResolvesIt', async () => {
    // Arrange
    flowServer(flow({ state: 'paused', pauseReason: 'sourceReauthorization' }), summary({ state: 'paused', pauseReason: 'sourceReauthorization', pausedAt: '2026-12-10T09:12:00Z' }));

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    const notice = page.querySelector('.flow-pause');
    expect(notice?.querySelector('b')?.textContent).toBe('Paused: connection needs re-authorization');
    expect(notice?.textContent).toContain('Contoso must be signed in again.');
    expect(button(notice as HTMLElement, 'Re-authorize').getAttribute('href')).toBe(`/connections/${contosoId}?reauthorize=1`);
    expect(page.querySelector('.switch')?.getAttribute('aria-pressed')).toBe('true');
  });

  it('render_FlowGone_SaysItNoLongerExistsWithALinkToTheList', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`GET /api/flows/${flowId}`]: { status: 404 } });

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    expect(page.querySelector('.empty h2')?.textContent).toBe('This flow no longer exists.');
    expect(button(page, 'Back to the flows').getAttribute('href')).toBe('/flows');
  });

  it('render_InactiveFailedLoadingAndSignedOut_EachShowItsState', async () => {
    // Inactive
    flowServer(flow(), summary(), { [`GET /api/flows/${flowId}`]: inactive });
    let page = await renderAt(`/flows/${flowId}`);
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Another instance holds the lease.');
    act(() => root?.unmount());

    // Failed
    flowServer(flow(), summary(), { [`GET /api/flows/${flowId}`]: { status: 500 } });
    page = await renderAt(`/flows/${flowId}`);
    expect(page.querySelector('[role="alert"] b')?.textContent).toBe('Could not load the flow.');
    act(() => root?.unmount());

    // Loading
    flowServer(flow(), summary(), { [`GET /api/flows/${flowId}`]: () => new Promise<Answer>(() => {}) });
    page = await renderAt(`/flows/${flowId}`);
    expect(page.querySelector('[role="status"]')?.textContent).toBe('Loading the flow…');
    act(() => root?.unmount());

    // Signed out
    flowServer(flow(), summary(), { [`GET /api/flows/${flowId}`]: { status: 401 } });
    await renderAt(`/flows/${flowId}`);
    expect(sessionEnded).toHaveBeenCalled();
  });

  it('switchAndRun_ClickedTwiceWhileSending_SendOnce', async () => {
    // Arrange
    let answers: ((value: Answer) => void)[] = [];
    const pending = () => new Promise<Answer>((resolve) => answers.push(resolve));
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/disable`]: pending, [`POST /api/flows/${flowId}/run`]: pending });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page, 'Run now'));
    await click(button(page, 'Run now'));
    await click(page.querySelector('.switch') as HTMLButtonElement);

    // Assert
    expect(calls(`POST /api/flows/${flowId}/run`)).toHaveLength(1);
    expect(calls(`POST /api/flows/${flowId}/disable`)).toHaveLength(0);
    await act(async () => answers[0]({ status: 409, body: { reason: 'noFreeSlot' } }));
    await settle();
    answers = [];
    await click(page.querySelector('.switch') as HTMLButtonElement);
    await click(page.querySelector('.switch') as HTMLButtonElement);
    expect(calls(`POST /api/flows/${flowId}/disable`)).toHaveLength(1);
    await act(async () => answers[0]({ status: 500 }));
    await settle();
  });

  it('switch_AnsweredBadRequest_SaysItWasRefused', async () => {
    // Arrange
    flowServer(flow({ state: 'disabled' }), summary({ state: 'disabled' }), {
      [`POST /api/flows/${flowId}/enable`]: { status: 400, body: { title: 'The request is not valid.' } },
      [`POST /api/flows/${flowId}/run`]: { status: 400, body: {} },
    });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(page.querySelector('.switch') as HTMLButtonElement);

    // Assert
    expect(page.querySelector('.flow-notice')?.textContent).toBe('The request is not valid.');
  });

  it('runNow_AnsweredBadRequest_SaysItWasRefused', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`POST /api/flows/${flowId}/run`]: { status: 400, body: {} } });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page, 'Run now'));

    // Assert
    expect(page.querySelector('.flow-notice')?.textContent).toBe('CretFlow refused this change.');
  });

  it('poll_AnswerOlderThanASwitch_DoesNotShowTheOldState', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    let state: 'active' | 'disabled' = 'active';
    let stale: (value: Answer) => void = () => {};
    server({
      [`GET /api/flows/${flowId}`]: () => ({ status: 200, body: flow({ state }) }),
      'GET /api/connections': { status: 200, body: { connections: [contoso, google] } },
      [`POST /api/flows/${flowId}/disable`]: () => {
        state = 'disabled';
        return { status: 204 };
      },
    });
    const page = await renderAt(`/flows/${flowId}`);
    routes[`GET /api/flows/${flowId}`] = () => new Promise<Answer>((resolve) => (stale = resolve));
    await act(async () => vi.advanceTimersByTime(30000));
    await settle();
    routes[`GET /api/flows/${flowId}`] = () => ({ status: 200, body: flow({ state }) });

    // Act
    await click(page.querySelector('.switch') as HTMLButtonElement);
    await act(async () => stale({ status: 200, body: flow({ state: 'active' }) }));
    await settle();

    // Assert
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Disabled');
    expect(page.querySelector('.switch')?.getAttribute('aria-pressed')).toBe('false');
  });

  it('save_TryAgainAfterNoAnswer_SendsWhatTheFormHoldsNow', async () => {
    // Arrange
    flowServer(flow(), summary(), { [`PUT /api/flows/${flowId}/definition`]: { status: 500 } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');
    await submit(page.querySelector('form') as HTMLFormElement);
    routes[`PUT /api/flows/${flowId}/definition`] = { status: 200, body: { version: 8, name: 'Contoso to Clients' } };
    await type(field(page, 'Days back'), '21');

    // Act
    await click(button(page, 'Try again'));

    // Assert
    const sent = calls(`PUT /api/flows/${flowId}/definition`)[1] as { definition: { nodes: { settings: { daysBack?: number } }[] } };
    expect(sent.definition.nodes[0].settings.daysBack).toBe(21);
    expect(page.querySelector('.flow-form-foot [role="status"]')?.textContent).toBe('Saved as version 8.');
  });

  it('render_UnknownFlowAddress_ShowsNotFound', async () => {
    // Arrange
    server({});

    // Act
    const page = await renderAt('/flows/contoso');

    // Assert
    expect(page.querySelector('h1')?.textContent).toBe('Page not found');
  });
});

describe('Deleting a flow', () => {
  const deletePath = `DELETE /api/flows/${flowId}`;

  async function openDeleteDialog(page: HTMLElement): Promise<HTMLElement> {
    await click(page.querySelector('[aria-label="More actions for Contoso to Clients"]') as HTMLElement);
    await click(button(document.body, 'Delete'));
    const dialog = document.querySelector<HTMLElement>('[role="dialog"]');
    if (dialog === null) {
      throw new Error('No dialog.');
    }

    return dialog;
  }

  function dialogChoice(dialog: HTMLElement, label: string): HTMLInputElement {
    return choice(dialog, 'What happens to its events on Google', label);
  }

  async function press(key: string) {
    await act(async () => document.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })));
    await settle();
  }

  it.each([
    ['remove', 'Remove its 186 events from Google', { status: 202, body: { remaining: 186 } }],
    ['keep', 'Keep the events on Google as ordinary events', { status: 204 }],
  ] as const)('delete_%sChosen_SendsTheChoiceAndGoesToTheFlows', async (mirrors, label, answer) => {
    // Arrange
    flowServer(flow(), summary(), { [deletePath]: answer, 'GET /api/flows': { status: 200, body: { flows: [summary()] } } });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);

    // Act
    await click(dialogChoice(dialog, label));
    await click(button(dialog, 'Delete'));

    // Assert
    expect(calls(deletePath)).toEqual([{ mirrors }]);
    expect(window.location.pathname).toBe('/flows');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });

  // S-039: "keep" for a flow whose Google connection must be signed in again deletes the flow and leaves its stop marker;
  // the dialog says so at that moment and goes to the flows once the owner closes it.
  it('delete_KeepAnsweredMarkerLeft_SaysToDeleteTheMarkerInGoogleThenGoesToTheFlows', async () => {
    // Arrange
    flowServer(flow(), summary(), { [deletePath]: { status: 200, body: { markerLeft: true } }, 'GET /api/flows': { status: 200, body: { flows: [] } } });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);
    await click(dialogChoice(dialog, 'Keep the events on Google as ordinary events'));

    // Act
    await click(button(dialog, 'Delete'));
    const text = document.querySelector('[role="dialog"]')?.textContent ?? '';
    const pathWhileShown = window.location.pathname;
    await click(button(document.querySelector('[role="dialog"]') as HTMLElement, 'Close'));

    // Assert
    expect(text).toContain('Contoso to Clients is deleted');
    expect(text).toContain('[!] CretFlow: Contoso to Clients stopped');
    expect(text).toContain('Delete that event in Google Calendar yourself');
    expect(pathWhileShown).toBe(`/flows/${flowId}`);
    expect(window.location.pathname).toBe('/flows');
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });

  it('dialog_Opened_NamesTheFlowAndTheCountGivesTheFirstChoiceFocusAndChoosesNothing', async () => {
    // Arrange
    flowServer(flow(), summary({ linkCount: 1 }));
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    const dialog = await openDeleteDialog(page);

    // Assert
    expect(dialog.querySelector('h2')?.textContent).toBe('Delete Contoso to Clients?');
    const remove = dialogChoice(dialog, 'Remove its 1 event from Google');
    expect(document.activeElement).toBe(remove);
    expect([remove, dialogChoice(dialog, 'Keep the events on Google as ordinary events')].map((input) => input.checked)).toEqual([false, false]);
    expect(button(dialog, 'Cancel')).toBeDefined();
  });

  it('dialog_DeleteWithoutAChoice_SendsNothingAndAsksForOne', async () => {
    // Arrange
    flowServer(flow(), summary(), { [deletePath]: { status: 204 } });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);

    // Act
    await click(button(dialog, 'Delete'));
    await press('Enter');

    // Assert
    expect(calls(deletePath)).toHaveLength(0);
    expect(groupErrorOf(dialog, 'What happens to its events on Google')).toBe('Choose whether to remove or keep the events.');
    expect(document.activeElement).toBe(dialogChoice(dialog, 'Remove its 186 events from Google'));
    expect(window.location.pathname).toBe(`/flows/${flowId}`);
  });

  it('dialog_DoubleClickOnDelete_SendsOneRequest', async () => {
    // Arrange: the answer waits, so the second click lands while the first request is under way.
    let answer: (value: Answer) => void = () => undefined;
    flowServer(flow(), summary(), { [deletePath]: () => new Promise<Answer>((resolve) => (answer = resolve)) });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);
    await click(dialogChoice(dialog, 'Remove its 186 events from Google'));
    const deleteButton = button(dialog, 'Delete');

    // Act
    await act(async () => {
      deleteButton.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 }));
      deleteButton.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 }));
    });
    await settle();
    answer({ status: 202, body: { remaining: 186 } });
    await settle();

    // Assert
    expect(calls(deletePath)).toEqual([{ mirrors: 'remove' }]);
    expect(window.location.pathname).toBe('/flows');
  });

  it('dialog_Escape_ClosesSendsNothingAndGivesTheMenuButtonTheFocusBack', async () => {
    // Arrange
    flowServer(flow(), summary(), { [deletePath]: { status: 204 } });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);
    await click(dialogChoice(dialog, 'Keep the events on Google as ordinary events'));

    // Act
    await press('Escape');

    // Assert
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(calls(deletePath)).toHaveLength(0);
    expect(document.activeElement?.getAttribute('aria-label')).toBe('More actions for Contoso to Clients');
  });

  it('dialog_TabFromTheLastControl_StaysInsideTheDialog', async () => {
    // Arrange
    flowServer(flow(), summary());
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);
    const deleteButton = button(dialog, 'Delete') as HTMLButtonElement;
    deleteButton.focus();

    // Act
    await press('Tab');

    // Assert
    expect(dialog.contains(document.activeElement)).toBe(true);
    expect(document.activeElement).not.toBe(deleteButton);
  });

  it.each([
    ['runInProgress', 'A run of this flow is in progress. Try again when it has ended.'],
    ['illegalTransition', 'This flow is being deleted already.'],
    ['flowChanged', 'The flow changed at the same moment, so nothing was deleted. Try again.'],
    ['markerNotRemoved', "The flow's stop marker could not be removed from the Google calendar just now, so nothing was deleted. Try again in a minute."],
  ])('dialog_Answered%s_SaysSoInTheDialogAndStays', async (reason, text) => {
    // Arrange
    flowServer(flow(), summary(), { [deletePath]: { status: 409, body: { reason } } });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);
    await click(dialogChoice(dialog, 'Remove its 186 events from Google'));

    // Act
    await click(button(dialog, 'Delete'));

    // Assert
    expect(dialog.querySelector('.form-error')?.textContent).toBe(text);
    expect(window.location.pathname).toBe(`/flows/${flowId}`);
  });

  it('dialog_InstanceNotActiveThenFailedThenDone_ShowsEachStateAndTryAgainSendsTheChoiceAgain', async () => {
    // Arrange
    const answers: Answer[] = [inactive, { status: 500 }, { status: 204 }];
    flowServer(flow(), summary(), { [deletePath]: () => answers.shift() ?? { status: 204 } });
    const page = await renderAt(`/flows/${flowId}`);
    const dialog = await openDeleteDialog(page);
    await click(dialogChoice(dialog, 'Keep the events on Google as ordinary events'));

    // Act
    await click(button(dialog, 'Delete'));
    const inactiveText = dialog.querySelector('.body')?.textContent;
    await click(button(dialog, 'Try again'));
    const failedText = dialog.querySelector('[role="alert"]')?.textContent;
    await click(button(dialog, 'Try again'));

    // Assert
    expect(inactiveText).toContain('This CretFlow instance is not active.');
    expect(failedText).toContain('Could not delete the flow.');
    expect(calls(deletePath)).toEqual([{ mirrors: 'keep' }, { mirrors: 'keep' }, { mirrors: 'keep' }]);
    expect(window.location.pathname).toBe('/flows');
  });

  it('dialog_FlowGoneOrSessionEnded_ShowsTheFlowGoneOrEndsTheSession', async () => {
    // Arrange
    flowServer(flow(), summary(), { [deletePath]: { status: 404 } });
    const page = await renderAt(`/flows/${flowId}`);
    let dialog = await openDeleteDialog(page);
    await click(dialogChoice(dialog, 'Remove its 186 events from Google'));

    // Act: gone
    await click(button(dialog, 'Delete'));

    // Assert
    expect(page.textContent).toContain('This flow no longer exists.');
    expect(document.querySelector('[role="dialog"]')).toBeNull();

    // Act: signed out
    act(() => root?.unmount());
    flowServer(flow(), summary(), { [deletePath]: { status: 401 } });
    const again = await renderAt(`/flows/${flowId}`);
    dialog = await openDeleteDialog(again);
    await click(dialogChoice(dialog, 'Remove its 186 events from Google'));
    await click(button(dialog, 'Delete'));

    // Assert
    expect(sessionEnded).toHaveBeenCalled();
  });

  it('deleting_RemovalUnderWay_ShowsTheEventsLeftWithoutActionsOrMenu', async () => {
    // Arrange
    flowServer(flow({ state: 'deleting' }), summary({ state: 'deleting', linkCount: 25, running: true, progress: { read: 0, applied: 15, total: 40 } }));

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    const notice = page.querySelector('.flow-deleting');
    expect(notice?.querySelector('b')?.textContent).toBe('Removing events: 25 left');
    expect(notice?.querySelectorAll('button')).toHaveLength(0);
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Deleting: 25 events left');
    expect(page.querySelector('[aria-haspopup="menu"]')).toBeNull();
    expect(button(page, 'Run now').getAttribute('aria-disabled')).toBe('true');
    expect(page.querySelector('.flow-head-note')?.textContent).toBe('The flow is being deleted');
    expect(page.querySelector<HTMLFieldSetElement>('fieldset.flow-form-lock')?.disabled).toBe(true);
  });

  it('deleting_Stuck_ShowsTheEventsLeftWithRetryAndKeepTheRest', async () => {
    // Arrange
    flowServer(flow({ state: 'deleting' }), summary({ state: 'deleting', linkCount: 25, deletionStuck: true }), {
      [`POST /api/flows/${flowId}/deletion/retry`]: { status: 202, body: { remaining: 25 } },
    });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    const notice = page.querySelector<HTMLElement>('.flow-deleting') ?? page;
    const title = notice.querySelector('b')?.textContent;
    const badge = page.querySelector('.flow-head .badge')?.textContent;
    await click(button(notice, 'Retry'));

    // Assert
    expect(title).toBe('Removing events stopped: 25 left');
    expect(badge).toBe('Deletion stopped: 25 events left');
    expect(button(notice, 'Keep the rest')).toBeDefined();
    expect(calls(`POST /api/flows/${flowId}/deletion/retry`)).toHaveLength(1);
  });

  // S-056: a removal stuck with only the flow's stop marker left says so, as the attention item does, on the flow page
  // and on its card, instead of "0 left".
  it('deleting_StuckWithOnlyTheStopMarkerLeft_SaysSoOnThePageAndOnItsCard', async () => {
    // Arrange
    flowServer(flow({ state: 'deleting' }), summary({ state: 'deleting', linkCount: 0, deletionStuck: true }));
    const page = await renderAt(`/flows/${flowId}`);
    const notice = page.querySelector<HTMLElement>('.flow-deleting') ?? page;
    const onThePage = [notice.querySelector('b')?.textContent, notice.querySelector('p')?.textContent, page.querySelector('.flow-head .badge')?.textContent];
    act(() => root?.unmount());
    server({ 'GET /api/flows': { status: 200, body: { flows: [summary({ state: 'deleting', linkCount: 0, deletionStuck: true })] } } });

    // Act
    const list = await renderAt('/flows');

    // Assert
    expect(onThePage).toEqual([
      'Removing events stopped: the stop marker is left',
      "The flow's events are removed, but CretFlow could not remove its stop marker from the Google calendar, for example because the Google connection must be signed in again. Retry once that is resolved, or keep the rest to delete the flow now.",
      'Deletion stopped: stop marker left',
    ]);
    expect(button(notice, 'Retry')).toBeDefined();
    expect(button(notice, 'Keep the rest')).toBeDefined();
    expect([...list.querySelectorAll('.flow-card .badge')].map((badge) => badge.textContent)).toEqual(['Deletion stopped: stop marker left']);
    expect(page.textContent).not.toContain('0 left');
  });

  // Its "Keep the rest" asks before it deletes the flow, and says what happens to the stop marker rather than to
  // "0 events".
  it('deleting_StuckWithOnlyTheStopMarkerLeftKeepTheRest_AsksAboutTheMarkerNotZeroEvents', async () => {
    // Arrange
    flowServer(flow({ state: 'deleting' }), summary({ state: 'deleting', linkCount: 0, deletionStuck: true }), {
      [`POST /api/flows/${flowId}/deletion/keep`]: { status: 204 },
    });
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(button(page.querySelector('.flow-deleting') ?? page, 'Keep the rest'));

    // Assert
    const dialog = document.querySelector<HTMLElement>('[role="dialog"]') ?? document.body;
    expect([dialog.querySelector('h2')?.textContent, dialog.querySelector('.body')?.textContent]).toEqual([
      'Delete the flow now?',
      'Contoso to Clients is deleted now. Its events are already removed from Google; CretFlow removes its stop marker too, or tells you when the marker has to stay.',
    ]);
    expect(dialog.textContent).not.toContain('0 events');
    await click(button(dialog, 'Delete the flow'));
    expect(calls(`POST /api/flows/${flowId}/deletion/keep`)).toHaveLength(1);
  });

  it('deleting_KeepTheRestConfirmed_SendsKeepAndGoesToTheFlows', async () => {
    // Arrange
    flowServer(flow({ state: 'deleting' }), summary({ state: 'deleting', linkCount: 25, deletionStuck: true }), {
      [`POST /api/flows/${flowId}/deletion/keep`]: { status: 204 },
    });
    const page = await renderAt(`/flows/${flowId}`);
    await click(button(page.querySelector('.flow-deleting') ?? page, 'Keep the rest'));
    const dialog = document.querySelector<HTMLElement>('[role="dialog"]') ?? document.body;
    const body = dialog.querySelector('.body')?.textContent;
    const focused = document.activeElement?.textContent;

    // Act
    await click(button(dialog, 'Keep the rest and delete'));

    // Assert
    expect(body).toBe('Contoso to Clients is deleted now. Its 25 events that were not removed stay on Google as ordinary events.');
    expect(focused).toBe('Cancel');
    expect(calls(`POST /api/flows/${flowId}/deletion/keep`)).toHaveLength(1);
    expect(window.location.pathname).toBe('/flows');
  });

  it('deleting_RemovalFinished_GoesToTheFlows', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    let gone = false;
    const deleting = { ...flow(), ...summary({ state: 'deleting', linkCount: 2, running: true }) };
    flowServer(flow({ state: 'deleting' }), summary(), { [`GET /api/flows/${flowId}`]: () => (gone ? { status: 404 } : { status: 200, body: deleting }) });
    await renderAt(`/flows/${flowId}`);

    // Act
    gone = true;
    await act(async () => vi.advanceTimersByTime(5000));
    await settle();

    // Assert
    expect(window.location.pathname).toBe('/flows');
  });

  // S-050 with S-052: the header keeps the menu with Delete and the facts keep the link to the flow's activity; while
  // the flow is being deleted the menu goes and the link stays, since its runs stay in the activity.
  it('page_MenuAndActivityLink_BothShownAndOnlyTheLinkWhileDeleting', async () => {
    // Arrange
    flowServer(flow(), summary());
    const page = await renderAt(`/flows/${flowId}`);
    const before = [page.querySelector('[aria-haspopup="menu"]') !== null, page.querySelector('.flow-facts-link')?.getAttribute('href')];
    act(() => root?.unmount());
    flowServer(flow({ state: 'deleting' }), summary({ state: 'deleting', linkCount: 25 }));

    // Act
    const deleting = await renderAt(`/flows/${flowId}`);

    // Assert
    expect(before).toEqual([true, `/activity?flow=${flowId}`]);
    expect([deleting.querySelector('[aria-haspopup="menu"]') !== null, deleting.querySelector('.flow-facts-link')?.getAttribute('href')]).toEqual([false, `/activity?flow=${flowId}`]);
  });

  it('needsAttention_StoppedRemoval_CountsAndARemovalUnderWayDoesNot', () => {
    // Act
    const stopped = needsAttention(summary({ state: 'deleting', deletionStuck: true }));
    const underWay = needsAttention(summary({ state: 'deleting', running: true }));

    // Assert
    expect([stopped, underWay]).toEqual([true, false]);
  });

  it('list_FlowsBeingDeleted_ShowTheEventsLeftAndAStoppedRemovalNeedsAttention', async () => {
    // Arrange
    server({
      'GET /api/flows': {
        status: 200,
        body: { flows: [summary({ state: 'deleting', linkCount: 25 }), summary({ id: otherFlowId, name: 'Fabrikam to Clients', state: 'deleting', linkCount: 3, deletionStuck: true })] },
      },
    });

    // Act
    const page = await renderAt('/flows');

    // Assert
    expect([...page.querySelectorAll('.flow-card .badge')].map((badge) => badge.textContent)).toEqual(['Deleting: 25 events left', 'Deletion stopped: 3 events left']);
    expect(page.querySelectorAll('.flow-card .badge.warn')).toHaveLength(1);
  });
});

// S-054: renaming a flow on its page, the page reading only its own flow, and connections fixed once it has mirrors.
describe('Flow page API (S-054)', () => {
  const savePath = `PUT /api/flows/${flowId}/definition`;

  it('rename_Saved_SendsTheNameWithTheSaveAndShowsItInTheHeading', async () => {
    // Arrange
    let name = 'Contoso to Clients';
    flowServer(flow(), summary(), {
      [`GET /api/flows/${flowId}`]: () => ({ status: 200, body: flow({ name }) }),
      [savePath]: () => {
        name = 'Fabrikam to Clients';
        return { status: 200, body: { version: 7, name } };
      },
    });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Name'), '  Fabrikam to Clients ');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    const sent = calls(savePath)[0] as { name: string; expectedVersion: number };
    expect([sent.name, sent.expectedVersion]).toEqual(['  Fabrikam to Clients ', 7]);
    expect(page.querySelector('h1')?.textContent).toBe('Fabrikam to Clients');
    expect(field(page, 'Name').value).toBe('Fabrikam to Clients');
    expect(page.querySelector('.flow-form-foot [role="status"]')?.textContent).toBe('Saved as version 7.');
    const version = [...page.querySelectorAll('.flow-fact')].find((fact) => fact.querySelector('dt')?.textContent === 'Version');
    expect(version?.querySelector('dd')?.textContent).toBe('Version 7, saved 9 Dec, 08:00');
  });

  it('save_NameUnchanged_SendsNoName', async () => {
    // Arrange
    flowServer(flow(), summary(), { [savePath]: { status: 200, body: { version: 8, name: 'Contoso to Clients' } } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(calls(savePath)).toHaveLength(1);
    expect(Object.keys(calls(savePath)[0] as object)).toEqual(['definition', 'expectedVersion']);
  });

  it('rename_NameRefusedByTheServer_ShowsTheProblemAtTheNameField', async () => {
    // Arrange
    const message = "A flow's name has 1 to 60 characters.";
    flowServer(flow(), summary(), { [savePath]: { status: 400, body: { title: 'One or more validation errors occurred.', errors: { name: [message] } } } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Name'), 'a'.repeat(61));

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(errorOf(field(page, 'Name'))).toBe(message);
    expect(document.activeElement).toBe(field(page, 'Name'));
    expect(page.querySelector('h1')?.textContent).toBe('Contoso to Clients');
  });

  it('rename_EmptyName_IsRefusedAtTheFieldBeforeSending', async () => {
    // Arrange
    flowServer(flow(), summary());
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Name'), '   ');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(errorOf(field(page, 'Name'))).toBe('Enter a name.');
    expect(calls(savePath)).toHaveLength(0);
  });

  it('poll_FlowPage_ReadsOnlyItsOwnFlowAndShowsItsCounts', async () => {
    // Arrange
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    let line = summary({ running: true, progress: { read: 40, applied: 12, total: 40 } });
    flowServer(flow(), summary(), { [`GET /api/flows/${flowId}`]: () => ({ status: 200, body: { ...flow(), ...line } }) });
    const page = await renderAt(`/flows/${flowId}`);
    expect(page.querySelector('.flow-head .badge')?.textContent).toBe('Running (12 of 40)');

    // Act
    line = summary({ mirroredCount: 190, unansweredCount: 4 });
    await act(async () => vi.advanceTimersByTime(5000));
    await settle();
    await act(async () => vi.advanceTimersByTime(30000));
    await settle();

    // Assert
    expect(calls('GET /api/flows')).toHaveLength(0);
    expect(calls(`GET /api/flows/${flowId}`)).toHaveLength(3);
    const facts = [...page.querySelectorAll('.flow-fact')].map((fact) => fact.textContent);
    expect(facts).toContain('Mirrored events190');
    expect(facts).toContain('Unanswered invitations4');
  });

  it('render_ConnectionsFixed_ShowsThemAsTextWithTheWayToMirrorAnotherCalendar', async () => {
    // Arrange
    flowServer(flow({ connectionsFixed: true }), summary());

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    const fixed = page.querySelector('.flow-fixed');
    const parts = [...(fixed?.querySelectorAll('dt, dd b, dd small') ?? [])].map((part) => part.textContent);
    expect(parts).toEqual(['Microsoft 365 connection', 'Contoso', 'mirror@contoso.example.com', 'Google connection', 'Personal Google', 'Target calendar: Clients']);
    expect(page.querySelectorAll('input[type="radio"][name$="sourceConnectionId"], input[type="radio"][name$="targetConnectionId"]')).toHaveLength(0);
    const hint = document.getElementById(fixed?.getAttribute('aria-describedby') ?? '');
    expect(hint?.textContent).toBe(
      'This flow has events on Google, so its connections and calendar stay as they are. To mirror another calendar, delete this flow and create a new one.',
    );
  });

  it('poll_ConnectionsFixedAfterAnUnsavedChoice_ShowsAndSavesTheFlowsOwnConnections', async () => {
    // Arrange: the owner chose another source, and a run then put the flow's first event on Google.
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const freeId = '00000000-0000-0000-0000-000000000014';
    const free = connection({ id: freeId, label: 'Northwind Traders', accountName: 'mirror@northwind.example.com' });
    let fixed = false;
    flowServer(flow(), summary(), {
      [`GET /api/flows/${flowId}`]: () => ({ status: 200, body: { ...flow({ connectionsFixed: fixed }), ...summary() } }),
      'GET /api/connections': { status: 200, body: { connections: [contoso, free, google] } },
      [savePath]: { status: 200, body: { version: 8, name: 'Contoso to Clients' } },
    });
    const page = await renderAt(`/flows/${flowId}`);
    await click(choice(page, 'Microsoft 365 connection', 'Northwind Traders'));
    await type(field(page, 'Days back'), '14');
    fixed = true;
    await act(async () => vi.advanceTimersByTime(30000));
    await settle();

    // Act
    const shown = [...page.querySelectorAll('.flow-fixed dd b')].map((part) => part.textContent);
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(shown).toEqual(['Contoso', 'Personal Google']);
    const sent = calls(savePath)[0] as { definition: { nodes: { connectionId: string | null }[] } };
    expect(sent.definition.nodes.map((node) => node.connectionId)).toEqual([contosoId, null, googleId]);
  });

  it('render_ConnectionsNotFixed_OffersTheConnections', async () => {
    // Arrange
    flowServer(flow({ connectionsFixed: false }), summary());

    // Act
    const page = await renderAt(`/flows/${flowId}`);

    // Assert
    expect(page.querySelector('.flow-fixed')).toBeNull();
    expect(choice(page, 'Google connection', 'Personal Google').checked).toBe(true);
  });

  it.each([
    [
      'connectionsFixed',
      'This flow already has events on Google, so its connections and calendar cannot change. To mirror another calendar, delete this flow and create a new one.',
    ],
    ['runInProgress', 'A run of this flow is in progress, and it may be writing events now. Change the connections when it has ended.'],
  ])('save_Answered%s_SaysWhy', async (reason, text) => {
    // Arrange
    flowServer(flow(), summary(), { [savePath]: { status: 409, body: { reason } } });
    const page = await renderAt(`/flows/${flowId}`);
    await type(field(page, 'Days back'), '14');

    // Act
    await submit(page.querySelector('form') as HTMLFormElement);

    // Assert
    expect(page.querySelector('.flow-notice b')?.textContent).toBe(text);
    expect(field(page, 'Days back').value).toBe('14');
  });

  it('deleteDialog_Keep_SaysWhatKeepMeansLater', async () => {
    // Arrange
    flowServer(flow(), summary());
    const page = await renderAt(`/flows/${flowId}`);

    // Act
    await click(page.querySelector('[aria-label="More actions for Contoso to Clients"]') as HTMLElement);
    await click(button(document.body, 'Delete'));

    // Assert
    const keep = choice(document.querySelector('[role="dialog"]') as HTMLElement, 'What happens to its events on Google', 'Keep the events on Google as ordinary events');
    expect(keep.closest('label')?.querySelector('small')?.textContent).toBe(
      'They stay as they are now. CretFlow no longer changes or removes them. A new flow for the same calendar later makes new copies beside them, and the kept events no longer follow changes.',
    );
  });
});
