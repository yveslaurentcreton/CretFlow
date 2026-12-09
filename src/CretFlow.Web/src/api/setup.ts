import { invalidFields, sendJson } from './http';

export type SetupStatus = 'open' | 'done';

export type NewOwner = {
  displayName: string;
  userName: string;
  password: string;
};

export type CreateOwnerOutcome =
  | { kind: 'created' }
  | { kind: 'invalid'; fields: string[] }
  | { kind: 'closed' }
  | { kind: 'failed' };

// GET /api/setup answers 204 while no owner exists, and 404 for good once one does.
export async function getSetupStatus(): Promise<SetupStatus> {
  const response = await fetch('/api/setup', { headers: { Accept: 'application/json' } });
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
    if (response.ok) {
      return { kind: 'created' };
    }

    if (response.status === 404 || response.status === 409) {
      return { kind: 'closed' };
    }

    const fields = response.status === 400 ? await invalidFields(response) : [];
    return fields.length === 0 ? { kind: 'failed' } : { kind: 'invalid', fields };
  } catch {
    return { kind: 'failed' };
  }
}
