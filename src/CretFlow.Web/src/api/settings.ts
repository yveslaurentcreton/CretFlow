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
