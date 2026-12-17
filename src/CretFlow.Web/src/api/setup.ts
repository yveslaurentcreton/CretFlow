import { discardBody, invalidFields, sendJson } from './http';

export type SetupStatus = 'open' | 'done';

export type NewOwner = {
  setupCode: string;
  displayName: string;
  userName: string;
  password: string;
};

export type CreateOwnerOutcome =
  | { kind: 'created' }
  | { kind: 'wrong-code' }
  | { kind: 'invalid'; fields: string[] }
  | { kind: 'rate-limited' }
  | { kind: 'closed' }
  | { kind: 'failed' };

// GET /api/setup answers 204 while no owner exists, and 404 for good once one does.
export async function getSetupStatus(): Promise<SetupStatus> {
  const response = await fetch('/api/setup', { headers: { Accept: 'application/json' } });
  discardBody(response);
  if (response.status === 204) {
    return 'open';
  }

  if (response.status === 404) {
    return 'done';
  }

  throw new Error(`GET /api/setup answered ${response.status}`);
}

export async function createOwner(owner: NewOwner): Promise<CreateOwnerOutcome> {
  try {
    const response = await sendJson('POST', '/api/setup', owner);
    if (response.status !== 400) {
      discardBody(response);
    }

    if (response.ok) {
      return { kind: 'created' };
    }

    if (response.status === 404 || response.status === 409) {
      return { kind: 'closed' };
    }

    if (response.status === 429) {
      return { kind: 'rate-limited' };
    }

    // A missing or wrong setup code is refused before anything else of the request is looked at.
    const fields = response.status === 400 ? await invalidFields(response) : [];
    if (fields.includes('setupCode')) {
      return { kind: 'wrong-code' };
    }

    return fields.length === 0 ? { kind: 'failed' } : { kind: 'invalid', fields };
  } catch {
    return { kind: 'failed' };
  }
}
