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
