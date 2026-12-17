import { expect, test } from '@playwright/test';

// The flow page in Chromium, with the image's own build and style sheet (S-056). The image holds no flow, since a flow
// needs connections that have signed in, so this test answers the page's requests in the browser with sample data; no
// request reaches the image's API. What it checks is the page and its style sheet.

const flowId = '00000000-0000-0000-0000-0000000000f1';
const sourceId = '00000000-0000-0000-0000-000000000011';
const targetId = '00000000-0000-0000-0000-000000000021';

function connection(id, provider, label, accountName) {
  return {
    id,
    provider,
    label,
    providerSettings: { clientId: '00000000-0000-0000-0000-000000000101', tenantId: provider === 'microsoft365' ? '00000000-0000-0000-0000-000000000001' : null, shape: provider === 'microsoft365' ? 'web' : null, calendarAccess: provider === 'google' ? 'owned' : null, redirectChoice: 'public' },
    accountName,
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
    lastRefreshAt: '2026-12-16T09:00:00Z',
    grantExpiresAt: null,
    targetCalendarId: provider === 'google' ? 'calendar-contoso-1' : null,
    targetCalendarName: provider === 'google' ? 'Contoso' : null,
    usedBy: [{ id: flowId, name: 'Contoso mirror' }],
  };
}

const summary = {
  id: flowId,
  name: 'Contoso mirror',
  state: 'active',
  pauseReason: null,
  pausedAt: null,
  sourceConnectionId: sourceId,
  sourceConnectionLabel: 'Contoso',
  targetConnectionId: targetId,
  targetConnectionLabel: 'Fabrikam',
  targetCalendarName: 'Contoso',
  lastRunAt: '2026-12-16T09:00:00Z',
  lastSuccessAt: '2026-12-16T09:00:00Z',
  lastChangeAt: '2026-12-16T08:00:00Z',
  mirroredCount: 3,
  unansweredCount: 0,
  linkCount: 3,
  deletionStuck: false,
  late: false,
  lastRebaselineAt: null,
  running: false,
  progress: null,
};

const flow = {
  ...summary,
  version: 1,
  definitionSavedAt: '2026-12-10T09:00:00Z',
  createdAt: '2026-12-10T09:00:00Z',
  nextDueAt: '2026-12-16T09:02:00Z',
  nextRebaselineAt: null,
  connectionsFixed: true,
  definition: {
    nodes: [
      { id: 'source', type: 'microsoft365.calendar.changes', connectionId: sourceId, settings: { daysBack: 7, daysAhead: 120, intervalMinutes: 2 }, position: { x: 0, y: 0 } },
      { id: 'shape', type: 'calendar.shape', connectionId: null, settings: { detailLevel: 'titleTimeLocation', marks: { unanswered: '[?]', tentative: '[~]', declined: '[x]' }, mirrorDeclined: false, privateAppointments: 'mask' }, position: { x: 240, y: 0 } },
      { id: 'target', type: 'google.calendar.mirror', connectionId: targetId, settings: { calendarId: 'calendar-contoso-1', calendarName: 'Contoso', reminders: 'none', markerEnabled: true, markerDelayMinutes: 30 }, position: { x: 480, y: 0 } },
    ],
    edges: [
      { from: 'source', to: 'shape' },
      { from: 'shape', to: 'target' },
    ],
    settings: { guard: { minimum: 20, percent: 25 } },
  },
};

const answers = {
  'GET /api/session': { userName: 'alex@example.com', displayName: 'Alex Example' },
  'GET /api/flows': { flows: [summary] },
  [`GET /api/flows/${flowId}`]: flow,
  'GET /api/connections': { connections: [connection(sourceId, 'microsoft365', 'Contoso', 'alex@contoso.example.com'), connection(targetId, 'google', 'Fabrikam', 'alex.example@example.com')] },
  'GET /api/node-types': { nodeTypes: [] },
  'GET /api/attention?state=open': { items: [] },
  'GET /api/settings/version': { version: '0.0.0-dev' },
};

test('the flow page has its notices region in the accessibility tree before the first notice', async ({ page }) => {
  await page.route('**/api/**', (route) => {
    const url = new URL(route.request().url());
    const body = answers[`${route.request().method()} ${url.pathname}${url.search}`];
    return route.fulfill({ status: body === undefined ? 404 : 200, contentType: 'application/json', body: JSON.stringify(body ?? {}) });
  });
  await page.goto(`/flows/${flowId}`);
  await expect(page.getByRole('heading', { name: 'Contoso mirror', level: 1 })).toBeVisible();

  // The region the page's notices are put into, empty while none is shown: a hidden element (display: none) is not in
  // the accessibility tree, so the first notice put into it might not be announced. Asked of Chromium itself.
  const region = page.locator('.flow-notices');
  await expect(region).toBeEmpty();
  await expect(region).toHaveAttribute('aria-live', 'polite');
  const client = await page.context().newCDPSession(page);
  const { root } = await client.send('DOM.getDocument', { depth: 0 });
  const { nodeId } = await client.send('DOM.querySelector', { nodeId: root.nodeId, selector: '.flow-notices' });
  const { nodes } = await client.send('Accessibility.getPartialAXTree', { nodeId, fetchRelatives: false });
  expect({ ignored: nodes[0].ignored, reasons: (nodes[0].ignoredReasons ?? []).map((reason) => reason.name) }).toEqual({ ignored: false, reasons: [] });
  expect(nodes[0].properties?.find((property) => property.name === 'live')?.value.value).toBe('polite');
});
