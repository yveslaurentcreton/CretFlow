import { discardBody, invalidFields, sendJson } from './http';

export type Owner = {
  userName: string;
  displayName: string;
};

export type Session = { kind: 'signed-in'; owner: Owner } | { kind: 'signed-out' };

export type SignInOutcome =
  | { kind: 'signed-in' }
  | { kind: 'rejected' }
  | { kind: 'locked'; until: Date }
  | { kind: 'rate-limited' }
  | { kind: 'failed' };

export type ChangePasswordOutcome =
  | { kind: 'changed' }
  | { kind: 'wrong-current-password' }
  | { kind: 'locked'; until: Date }
  | { kind: 'rate-limited' }
  | { kind: 'invalid'; fields: string[] }
  | { kind: 'signed-out' }
  | { kind: 'failed' };

// GET /api/session answers the current owner, or 401 without a session. Either way it renews the anti-forgery token.
export async function getSession(): Promise<Session> {
  const response = await fetch('/api/session', { headers: { Accept: 'application/json' } });
  if (response.status === 401) {
    discardBody(response);
    return { kind: 'signed-out' };
  }

  if (!response.ok) {
    discardBody(response);
    throw new Error(`GET /api/session answered ${response.status}`);
  }

  const owner = (await response.json()) as Owner;
  return { kind: 'signed-in', owner };
}

export async function signIn(userName: string, password: string, keepSignedIn: boolean): Promise<SignInOutcome> {
  try {
    const response = await sendJson('POST', '/api/session', { userName, password, keepSignedIn });
    if (response.status === 423) {
      return { kind: 'locked', until: await lockedUntil(response) };
    }

    discardBody(response);
    if (response.ok) {
      return { kind: 'signed-in' };
    }

    switch (response.status) {
      case 401:
        return { kind: 'rejected' };
      case 429:
        return { kind: 'rate-limited' };
      default:
        return { kind: 'failed' };
    }
  } catch {
    return { kind: 'failed' };
  }
}

export async function signOut(): Promise<boolean> {
  try {
    const response = await sendJson('DELETE', '/api/session');
    discardBody(response);
    return response.ok || response.status === 401;
  } catch {
    return false;
  }
}

export async function changePassword(currentPassword: string, newPassword: string): Promise<ChangePasswordOutcome> {
  try {
    const response = await sendJson('PUT', '/api/session/password', { currentPassword, newPassword });
    if (response.status === 423) {
      return { kind: 'locked', until: await lockedUntil(response) };
    }

    if (response.status !== 400) {
      discardBody(response);
    }

    if (response.ok) {
      return { kind: 'changed' };
    }

    switch (response.status) {
      case 401:
        return { kind: 'signed-out' };
      case 429:
        return { kind: 'rate-limited' };
    }

    if (response.status !== 400) {
      return { kind: 'failed' };
    }

    const fields = await invalidFields(response);
    if (fields.length === 0) {
      return { kind: 'failed' };
    }

    return fields.includes('currentPassword') ? { kind: 'wrong-current-password' } : { kind: 'invalid', fields };
  } catch {
    return { kind: 'failed' };
  }
}

async function lockedUntil(response: Response): Promise<Date> {
  const problem = (await response.json()) as { lockedUntil: string };
  return new Date(problem.lockedUntil);
}
