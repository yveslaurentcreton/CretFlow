export type Owner = {
  userName: string;
  displayName: string;
};

export type Session = { kind: 'signed-in'; owner: Owner } | { kind: 'signed-out' };

export type SignInOutcome = 'signed-in' | 'rejected' | 'failed';

// GET /api/session answers the current owner, or 401 without a session.
export async function getSession(): Promise<Session> {
  const response = await fetch('/api/session', { headers: { Accept: 'application/json' } });
  if (response.status === 401) {
    return { kind: 'signed-out' };
  }

  if (!response.ok) {
    throw new Error(`GET /api/session answered ${response.status}`);
  }

  const owner = (await response.json()) as Owner;
  return { kind: 'signed-in', owner };
}

export async function signIn(userName: string, password: string): Promise<SignInOutcome> {
  try {
    const response = await fetch('/api/session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json' },
      body: JSON.stringify({ userName, password }),
    });
    if (response.ok) {
      return 'signed-in';
    }

    return response.status === 401 ? 'rejected' : 'failed';
  } catch {
    return 'failed';
  }
}
