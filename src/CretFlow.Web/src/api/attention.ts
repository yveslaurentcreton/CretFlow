// The open attention items: conditions that need the owner, one item per condition.
export type AttentionItem = {
  id: string;
  kind: string;
  subject: { kind: string; id: string; label: string | null };
  firstSeenAt: string;
  lastSeenAt: string;
  resolvedAt: string | null;
  details: {
    reason: string | null;
    providerCode: string | null;
    providerError: string | null;
    stage: string | null;
    scope: string | null;
    testingHint: boolean;
    secretExpiresOn: string | null;
  };
  explanation: { text: string; action: string | null; guideSection: string | null } | null;
  action: { kind: string; connectionId: string | null } | null;
};

export async function getOpenAttentionItems(): Promise<AttentionItem[]> {
  const response = await fetch('/api/attention?state=open', { headers: { Accept: 'application/json' } });
  if (!response.ok) {
    throw new Error(`GET /api/attention answered ${response.status}`);
  }

  return ((await response.json()) as { items: AttentionItem[] }).items;
}

// The attention count in the sidebar reads the open items again when a change may have raised or resolved one.
export const attentionChangedEvent = 'cretflow:attention-changed';

export function announceAttentionChanged(): void {
  window.dispatchEvent(new Event(attentionChangedEvent));
}
