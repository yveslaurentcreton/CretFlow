import { afterEach, describe, expect, it, vi } from 'vitest';
import { getConnection, renameConnection } from './connections';
import { deleteFlow, enableFlow } from './flows';
import { changePassword, getSession, signIn, signOut } from './session';
import { getPublicUrl, getVersion } from './settings';
import { createOwner, getSetupStatus } from './setup';

// S-056: a browser keeps a request unfinished, and its connection busy, while the body of its answer is unread. Every
// wrapper that answers from the status alone uses the body all the same, as "Back up now" does since the backup
// follow-up of S-003: each case is a wrapper and a status that it returns or throws on without needing the body.

afterEach(() => {
  vi.unstubAllGlobals();
});

const owner = { setupCode: 'K7QF-2MXP-9RTD-4HWN', displayName: 'Alex Example', userName: 'alex@example.com', password: 'example-password-1' };
const flowId = '00000000-0000-0000-0000-0000000000f1';
const connectionId = '00000000-0000-0000-0000-000000000011';

type Case = [name: string, status: number, send: () => Promise<unknown>];

const cases: Case[] = [
  ['getVersion, not OK', 500, getVersion],
  ['getVersion, signed out', 401, getVersion],
  ['getPublicUrl, not OK', 500, getPublicUrl],
  ['getSession, signed out', 401, getSession],
  ['getSession, not OK', 500, getSession],
  ['getSetupStatus, owner exists', 404, getSetupStatus],
  ['getSetupStatus, not OK', 500, getSetupStatus],
  ['createOwner, created', 200, () => createOwner(owner)],
  ['createOwner, closed', 404, () => createOwner(owner)],
  ['createOwner, conflict', 409, () => createOwner(owner)],
  ['createOwner, rate-limited', 429, () => createOwner(owner)],
  ['createOwner, failed', 500, () => createOwner(owner)],
  ['signIn, signed in', 200, () => signIn(owner.userName, owner.password, false)],
  ['signIn, rejected', 401, () => signIn(owner.userName, owner.password, false)],
  ['signIn, rate-limited', 429, () => signIn(owner.userName, owner.password, false)],
  ['signIn, failed', 500, () => signIn(owner.userName, owner.password, false)],
  ['signOut, signed out', 200, signOut],
  ['signOut, no session', 401, signOut],
  ['signOut, failed', 500, signOut],
  ['changePassword, changed', 200, () => changePassword(owner.password, 'example-password-2')],
  ['changePassword, signed out', 401, () => changePassword(owner.password, 'example-password-2')],
  ['changePassword, rate-limited', 429, () => changePassword(owner.password, 'example-password-2')],
  ['changePassword, failed', 500, () => changePassword(owner.password, 'example-password-2')],
  ['call, signed out', 401, () => getConnection(connectionId)],
  ['call, not found', 404, () => getConnection(connectionId)],
  ['call, OK without a value', 200, () => renameConnection(connectionId, 'Contoso')],
  ['call, OK without a value of a flow', 200, () => enableFlow(flowId)],
  ['deleteFlow, deleted', 201, () => deleteFlow(flowId, 'keep')],
];

describe('the body of every answer', () => {
  it.each(cases)('%s (%i): the body is used', async (_, status, send) => {
    // Arrange
    const response = new Response(JSON.stringify({ title: 'Sample answer.' }), { status, headers: { 'Content-Type': 'application/json' } });
    vi.stubGlobal('fetch', vi.fn(async () => response));

    // Act
    await send().catch(() => undefined);

    // Assert
    expect(response.bodyUsed).toBe(true);
  });
});
