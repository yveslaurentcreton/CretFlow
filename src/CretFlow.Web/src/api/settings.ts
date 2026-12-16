import { sendJson } from './http';

export type PublicUrl = {
  publicUrl: string;
  redirectUri: string;
};

export async function getPublicUrl(): Promise<PublicUrl> {
  const response = await fetch('/api/settings/public-url', { headers: { Accept: 'application/json' } });
  if (!response.ok) {
    throw new Error(`GET /api/settings/public-url answered ${response.status}`);
  }

  return (await response.json()) as PublicUrl;
}

export type Version = {
  version: string;
};

export async function getVersion(): Promise<Version> {
  const response = await fetch('/api/settings/version', { headers: { Accept: 'application/json' } });
  if (!response.ok) {
    throw new Error(`GET /api/settings/version answered ${response.status}`);
  }

  return (await response.json()) as Version;
}

// A backup of the database as POST /api/settings/backups answers it: its file in the backups directory and the moment
// it was made.
export type Backup = {
  fileName: string;
  createdAt: string;
};

// "failed": CretFlow tried and could not write the backup, and logged why. "unconfirmed": no usable answer came, so
// nothing is known about the backup.
export type BackUpNowOutcome = { kind: 'written'; backup: Backup } | { kind: 'failed' } | { kind: 'unconfirmed' } | { kind: 'signed-out' };

export async function backUpNow(): Promise<BackUpNowOutcome> {
  try {
    const response = await sendJson('POST', '/api/settings/backups');
    if (response.ok) {
      // An answer from something in between, such as a proxy's page, is not a backup.
      const backup = (await response.json()) as Partial<Backup> | null;
      return typeof backup?.fileName === 'string' && typeof backup.createdAt === 'string'
        ? { kind: 'written', backup: { fileName: backup.fileName, createdAt: backup.createdAt } }
        : { kind: 'unconfirmed' };
    }

    // Only the status of such an answer is needed, but its body is read all the same, without waiting for it: while
    // a body is unread, a browser keeps the request unfinished and its connection busy. Cancelling the body does not
    // finish the request in Chromium; reading it does.
    void response.text().catch(() => undefined);
    switch (response.status) {
      case 401:
        return { kind: 'signed-out' };
      case 500:
        return { kind: 'failed' };
      default:
        return { kind: 'unconfirmed' };
    }
  } catch {
    return { kind: 'unconfirmed' };
  }
}
