import type { Connection } from '../../api/connections';
import type { GuidePage } from '../../app/docs';
import type { MessageKey } from '../../messages/messages';

// The form's own check of an id; the server is authoritative (REQ-004).
const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isGuid(value: string): boolean {
  return guid.test(value.trim());
}

const graphPrefix = 'https://graph.microsoft.com/';
const googlePrefix = 'https://www.googleapis.com/auth/';

// The calendar permission the connection holds, or asks for while it holds none, in its short form.
export function calendarPermission(connection: Connection): string | null {
  const scopes = connection.grantedScopes.length > 0 ? connection.grantedScopes : connection.requiredScopes;
  const calendar = scopes.find((scope) => scope.includes('Calendars.') || scope.includes('/auth/calendar'));
  return calendar === undefined ? null : calendar.replace(graphPrefix, '').replace(googlePrefix, '');
}

export const providerNames: Record<string, MessageKey> = {
  microsoft365: 'connections.provider.microsoft365',
  google: 'connections.provider.google',
};

export const reasonNames: Record<string, MessageKey> = {
  grantRejected: 'connections.reason.grantRejected',
  scopeMissing: 'connections.reason.scopeMissing',
  keysMissing: 'connections.reason.keysMissing',
  clientRejected: 'connections.reason.clientRejected',
  policyBlocked: 'connections.reason.policyBlocked',
};

// Where a Google row names a reason in Google's own term: its OAuth client, not an app registration (S-053).
export const googleReasonNames: Record<string, MessageKey> = {
  clientRejected: 'connections.reason.clientRejected.google',
};

export const guideSectionNames: Record<string, MessageKey> = {
  registration: 'guide.section.registration',
  'redirect-uri': 'guide.section.redirectUri',
  shapes: 'guide.section.shapes',
  secret: 'guide.section.secret',
  permissions: 'guide.section.permissions',
  'what-to-ask-the-tenants-administrator': 'guide.section.whatToAsk',
  're-authorization': 'guide.section.reauthorization',
  troubleshooting: 'guide.section.troubleshooting',
  project: 'guide.section.project',
  'consent-screen': 'guide.section.consentScreen',
  client: 'guide.section.client',
  'calendar-access': 'guide.section.calendarAccess',
};

export const whatToAskSection = 'what-to-ask-the-tenants-administrator';

// The sections of the Microsoft 365 setup guide (docs/microsoft365-setup.md) that the screen names or links to. The
// guide has a heading for each (guide.test.ts); the server's side of the same list is Microsoft365GuideSections.
export const microsoft365GuideSections = [
  'registration',
  'redirect-uri',
  'shapes',
  'secret',
  'permissions',
  whatToAskSection,
  're-authorization',
  'troubleshooting',
] as const;

export type Provider = 'microsoft365' | 'google';

// The guide page of a provider; its sections are the anchors of the Microsoft 365 guide (S-017) and the Google guide
// (S-018, the sections GoogleGuideSections names on the server).
export function guidePageOf(provider: Provider): GuidePage {
  return provider === 'google' ? 'google-setup.md' : 'microsoft365-setup.md';
}

export const googleGuide = {
  project: 'project',
  redirectUri: 'redirect-uri',
} as const;

// The sections of the Google setup guide (docs/google-setup.md) that the screen names or links to: those of googleGuide
// and those the server sends with an error. The guide has a heading for each (guide.test.ts); the server's side of the
// same list is GoogleGuideSections.
export const googleGuideSections = ['project', 'consent-screen', 'client', 'redirect-uri', 'calendar-access', 'troubleshooting'] as const;
