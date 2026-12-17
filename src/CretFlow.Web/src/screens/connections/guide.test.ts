import { describe, expect, it } from 'vitest';
import connectionsPage from '../../../../../docs/connections.md?raw';
import googleGuidePage from '../../../../../docs/google-setup.md?raw';
import guide from '../../../../../docs/microsoft365-setup.md?raw';
import en from '../../messages/en.json';
import { t, type MessageKey } from '../../messages/messages';
import { googleGuide, googleGuideSections, guideSectionNames, microsoft365GuideSections, whatToAskSection } from './values';

// Every section of the Microsoft 365 setup guide that the screen links to is a heading of the guide (S-017). The
// sections the server sends come from Microsoft365GuideSections, which the connector tests check against the same page.
// The same for the Google setup guide (S-018), whose server side is GoogleGuideSections.
const sources = import.meta.glob<string>('./*.tsx', { query: '?raw', import: 'default', eager: true });

// The anchors GitHub gives the headings outside fenced code, as scripts/check-links.mjs computes them.
function headingAnchors(markdown: string): Set<string> {
  const anchors = new Set<string>();
  const counts = new Map<string, number>();
  let fenced = false;
  for (const line of markdown.split(/\r?\n/)) {
    if (/^\s{0,3}(`{3,}|~{3,})/.test(line)) {
      fenced = !fenced;
      continue;
    }

    const heading = /^\s{0,3}#{1,6}\s+(.*?)(?:\s+#+\s*)?$/.exec(line);
    if (fenced || heading === null) {
      continue;
    }

    const slug = heading[1]
      .replace(/[*`]/g, '')
      .trim()
      .toLowerCase()
      .replace(/[^\p{L}\p{M}\p{N}\p{Pc} -]/gu, '')
      .replace(/ /g, '-');
    const count = counts.get(slug) ?? 0;
    counts.set(slug, count + 1);
    anchors.add(count === 0 ? slug : `${slug}-${count}`);
  }

  return anchors;
}

// Sections written as a literal in a GuideLink of the screen, such as <GuideLink section="registration">. A link that
// names its page points to another guide and is left out.
function literalSections(): string[] {
  return Object.values(sources).flatMap((source) =>
    [...source.matchAll(/<GuideLink\b([^>]*)>/g)]
      .filter((match) => !/\bpage=/.test(match[1]))
      .flatMap((match) => /\bsection="([^"]+)"/.exec(match[1])?.[1] ?? []),
  );
}

describe('the Microsoft 365 setup guide', () => {
  const anchors = headingAnchors(guide);

  it('has a heading for every section the screen names or links to', () => {
    const sections = new Set<string>([...microsoft365GuideSections, ...literalSections()]);

    expect(literalSections()).toContain('registration');
    expect([...sections].filter((section) => !anchors.has(section))).toEqual([]);
  });

  it('has a name on the screen for every section of the guide', () => {
    expect(microsoft365GuideSections.filter((section) => guideSectionNames[section] === undefined)).toEqual([]);
    expect(microsoft365GuideSections).toContain(whatToAskSection);
  });

  it('is read with the anchors GitHub gives its headings', () => {
    expect(anchors).toContain('what-to-ask-the-tenants-administrator');
    expect(anchors).toContain('re-authorization');
  });

  it('has one section about what to ask, named for the administrator of the tenant, and the screen names only that one', () => {
    const aboutWhatToAsk = (names: Iterable<string>) => [...names].filter((name) => name.startsWith('what-to-ask'));

    expect(whatToAskSection).toBe('what-to-ask-the-tenants-administrator');
    expect(aboutWhatToAsk(anchors)).toEqual([whatToAskSection]);
    expect(aboutWhatToAsk(Object.keys(guideSectionNames))).toEqual([whatToAskSection]);
    expect(guideSectionNames[whatToAskSection]).toBe('guide.section.whatToAsk');
  });
});

// Sections of the Google guide named in a GuideLink of the screen: a literal, as in <GuideLink page="google-setup.md"
// section="project">, or a member of googleGuide, as in section={googleGuide.redirectUri}.
function googleLinkSections(): string[] {
  const named: Record<string, string> = googleGuide;
  return Object.values(sources).flatMap((source) =>
    [...source.matchAll(/<GuideLink\b([^>]*)>/g)]
      .filter((match) => /\bpage="google-setup\.md"/.test(match[1]))
      .flatMap((match) => {
        const literal = /\bsection="([^"]+)"/.exec(match[1])?.[1];
        const member = /\bsection=\{googleGuide\.(\w+)\}/.exec(match[1])?.[1];
        return literal ?? (member === undefined ? [] : [named[member] ?? `googleGuide.${member}`]);
      }),
  );
}

describe('the Google setup guide', () => {
  const anchors = headingAnchors(googleGuidePage);

  it('has a heading for every section the screen names or links to', () => {
    const sections = new Set<string>([...googleGuideSections, ...googleLinkSections()]);

    expect(googleLinkSections()).toContain('project');
    expect(googleLinkSections()).toContain('redirect-uri');
    expect([...sections].filter((section) => !anchors.has(section))).toEqual([]);
  });

  it('lists every section the screen links to', () => {
    const listed = new Set<string>(googleGuideSections);

    expect(Object.values(googleGuide).filter((section) => !listed.has(section))).toEqual([]);
    expect(googleLinkSections().filter((section) => !listed.has(section))).toEqual([]);
  });

  it('has a name on the screen for every section of the guide', () => {
    expect(googleGuideSections.filter((section) => guideSectionNames[section] === undefined)).toEqual([]);
  });
});

// A page breaks its lines where it likes and writes the apostrophe as ', where the catalogue has ’.
const onOneLine = (markdown: string) => markdown.replace(/\s+/g, ' ');
const asThePagesWriteIt = (text: string) => text.replaceAll('’', "'");

// What the pages quote from the wizard is what the wizard shows (S-058): a label in bold, a sentence between quotation
// marks.
describe('the texts the pages quote from the wizard', () => {
  const microsoft365 = onOneLine(guide);
  const google = onOneLine(googleGuidePage);
  const connections = onOneLine(connectionsPage);

  it('gives the section about what to ask the name that the wizard gives its link and its panel', () => {
    const heading = guide.split(/\r?\n/).find((line) => headingAnchors(line).has(whatToAskSection));

    expect(heading).toBe(`## ${asThePagesWriteIt(t('guide.section.whatToAsk'))}`);
    expect(microsoft365).toContain(`the wizard's **${asThePagesWriteIt(t('connections.askIt.title'))}** lists`);
  });

  it('names the button that copies a refused sign-in for the administrator', () => {
    expect(microsoft365).toContain(`the wizard's **${asThePagesWriteIt(t('connections.error.copyForIt'))}** button copies`);
  });

  it('names the calendar name the wizard proposes, and shows it where the screen shows a calendar by its name', () => {
    const name = t('connections.calendar.defaultName');

    expect(connections).toContain(`**${t('connections.calendar.name')}** (**${name}** by default)`);
    expect(connections).toContain(`"${t('connections.target', { name })}"`);
    expect(google).toContain(`**${t('connections.calendar.name')}** (**${name}** is filled in;`);
    expect(google).toContain(`"${t('connections.calendar.done.target', { name })}"`);
  });

  it('describes a Microsoft 365 account in the words of the provider step', () => {
    const firstSentence = (text: string) => text.slice(0, text.indexOf('.'));
    const inASentence = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);

    expect(connections).toContain(`**${t('connections.provider.microsoft365')}**: ${inASentence(firstSentence(t('connections.wizard.provider.microsoft365')))},`);
  });

  // S-053: a row names the client a provider refused in that provider's term.
  it('names the reason that a provider refused the client as the row of each provider shows it', () => {
    expect(connections).toContain(
      `| **${asThePagesWriteIt(t('connections.reason.clientRejected'))}** (Microsoft 365) or **${asThePagesWriteIt(t('connections.reason.clientRejected.google'))}** (Google) |`,
    );
  });

  it('gives the reason for a dedicated calendar in the words of the calendar step', () => {
    const lastSentence = (text: string) => text.slice(text.lastIndexOf('. ') + 2);
    const reason = lastSentence(t('connections.calendar.intro.owned'));

    expect(lastSentence(t('connections.calendar.menuIntro.owned'))).toBe(reason);
    expect(google).toContain(reason);
  });
});

// A page outside fenced code and code spans, on one line.
function proseOf(markdown: string): string {
  let fenced = false;
  const prose = markdown
    .split(/\r?\n/)
    .filter((line) => {
      const fence = /^\s{0,3}(`{3,}|~{3,})/.test(line);
      fenced = fence ? !fenced : fenced;
      return !fence && !fenced;
    })
    .join('\n');
  return onOneLine(prose).replace(/`[^`]*`/g, '');
}

// The bold texts of a page outside fenced code and code spans, each on one line.
function boldTexts(markdown: string): string[] {
  return [...proseOf(markdown).matchAll(/\*\*(.+?)\*\*/g)].map((match) => match[1]);
}

// The texts of a page between quotation marks, "…" or “…”, outside fenced code and code spans, each on one line. A
// quotation inside another one is part of it.
function quotedTexts(markdown: string): string[] {
  return [...proseOf(markdown).matchAll(/"([^"]+)"|“([^”]+)”/g)].map((match) => match[1] ?? match[2]);
}

// Every text the setup guides quote from the wizard, at each place they quote it (S-053): the labels in bold, the hints
// and messages between quotation marks, and the hints a page repeats in a sentence of its own. Each entry is a piece of
// the page with the catalogue's text in its place, so a change of the text on either side fails it. What the pages
// quote from the server and from the connectors' resource files is held by the .NET tests: SetupGuideMessagesTests,
// GoogleSetupGuideTests and Microsoft365SetupGuideTests.
describe('every text the setup guides quote from the wizard', () => {
  const text = (key: MessageKey, values?: Record<string, string>) => asThePagesWriteIt(t(key, values));
  const label = (key: MessageKey, values?: Record<string, string>) => `**${text(key, values)}**`;
  const quoted = (key: MessageKey, values?: Record<string, string>) => `"${text(key, values)}"`;
  // A part of a catalogue text: the part while the catalogue's text holds it, otherwise the whole new text, which the
  // page does not hold either.
  const part = (key: MessageKey, piece: string) => (text(key).includes(piece) ? piece : text(key));
  // The start of a text, up to the placeholder the page leaves out: "Not available:" of "Not available: {reason}".
  const start = (key: MessageKey, placeholder: string) => text(key, { [placeholder]: '' }).trim();
  // What the provider said, as the pages write it: an ellipsis for the description, without quotation marks around it.
  const said = (key: MessageKey) => text(key, { description: '…' }).replace('“…”', '…');

  const microsoft365Quotes = [
    // Before you start
    `| Web, with a client secret | ${label('connections.wizard.shape.web')} |`,
    `| either; Web needs a secret, Mobile and desktop does not | ${label('connections.wizard.shape.public')} (preselected) or ${label('connections.wizard.shape.web')} |`,
    `| Mobile and desktop, without a secret | ${label('connections.wizard.shape.public')} |`,
    `its step ${label('connections.wizard.step.details')} shows the redirect URI and the permissions for your instance, with a ${label('connections.copy')} button.`,
    `The wizard is under ${label('nav.connections')} > ${label('connections.add')} > ${label('connections.provider.microsoft365')} > ${label('connections.wizard.continue')}.`,
    // Shapes
    `In the CretFlow list this shape shows as ${label('connections.shape.web')}.`,
    `In the CretFlow list this shape shows as ${label('connections.shape.public')}.`,
    `A shape that does not shows "${start('connections.wizard.shape.notAllowed', 'reason')}" with the reason`,
    // Redirect URI
    `CretFlow shows it in the wizard, under ${label('connections.setup.title')}, as ${label('connections.setup.redirect', { platform: '…' })}.`,
    `The wizard shows this path as ${quoted('connections.setup.where')}.`,
    // Permissions
    `The wizard lists the same permissions under ${label('connections.setup.permissions')}, each marked ${label('connections.setup.required')}:`,
    `As the wizard says, ${text('connections.setup.permissions.hint')}`,
    `A flow switched to the detail level “${text('flows.form.detail.full')}” on a connection that holds only Calendars.ReadBasic is not saved`,
    `only when no flow on it uses the detail level “${text('flows.form.detail.full')}” any more.`,
    // Secret
    `(The wizard calls this "${part('connections.setup.redirect.web', 'Certificates and secrets')}".)`,
    `In the wizard's step ${label('connections.wizard.step.details')}, enter the value under ${label('connections.wizard.secret')} and the date under ${label('connections.wizard.expiresOn')}.`,
    `the connection shows ${label('connections.state.secretExpiresSoon')} with the days left, and the attention list shows "${text('attention.connection.secretExpiresSoon.title', { subject: 'Contoso', date: '' }).trim()}" with the date.`,
    `After the date it shows ${label('connections.state.secretExpired')}. Without a date the connection shows ${label('connections.state.expiryUnknown')}.`,
    `In CretFlow, under ${label('nav.connections')}, select ${label('connections.action.secret')} on the connection (in its row, or in its menu).`,
    `Enter the value under ${label('connections.secret.secret')} and its expiry date, and select ${label('connections.secret.save')}.`,
    `the connection shows ${label('connections.state.reauthorizationRequired')} with the reason ${label('connections.reason.clientRejected')}. ${label('connections.action.secret')} is still the way out`,
    // Connect in CretFlow
    `In CretFlow, open ${label('nav.connections')} and select ${label('connections.add')}.`,
    `In step ${label('connections.wizard.step.provider')}, choose ${label('connections.provider.microsoft365')} and select ${label('connections.wizard.continue')}.`,
    `In step ${label('connections.wizard.step.details')}, enter: - ${label('connections.wizard.label')}: a name you will recognize in flows and activity,`,
    `- ${label('connections.wizard.tenant')} and ${label('connections.wizard.client')} from the app's **Overview** page;`,
    `- ${label('connections.wizard.shape')}: the shape you registered;`,
    `- for Web: ${label('connections.wizard.secret')} and, optionally, ${label('connections.wizard.expiresOn')}.`,
    `Select ${label('connections.wizard.continue')}. CretFlow stores the connection, which shows ${label('connections.state.pending')} in the list until the first sign-in succeeds.`,
    `In step ${label('connections.wizard.step.signIn')}, select ${label('connections.signIn.open')}.`,
    `paste it under ${label('connections.paste.label')} and select ${label('connections.paste.complete')}.`,
    `Step ${label('connections.wizard.step.done')} says the connection is connected, with the account and the tenant. The list shows it as ${label('connections.state.connected')}.`,
    `the wizard shows ${label('connections.error.refused')} with the code, what it means and what to do`,
    // What to ask the tenant's administrator
    `the wizard's ${label('connections.askIt.title')} lists the same four requests as below:`,
    `- ${label('connections.askIt.registration.title')}${part('connections.askIt.registration.body', ', where users may not register apps.')}`,
    `- ${label('connections.askIt.consent.title')} for \`Calendars.ReadBasic\``,
    `- ${label('connections.askIt.conditionalAccess.title')}${part('connections.askIt.conditionalAccess.body', ' for this app, where sign-in from an unmanaged device is blocked')}`,
    `- ${label('connections.askIt.assignment.title')}${text('connections.askIt.assignment.body')}`,
    `the wizard's ${label('connections.error.copyForIt')} button copies the code, its explanation, what to do and the permissions in one line.`,
    // Re-authorization
    `it shows ${label('connections.state.reauthorizationRequired')} with a reason, and the attention list shows it.`,
    `In ${label('nav.connections')}, select ${label('connections.action.reauthorize')} on the connection.`,
    `The wizard opens as ${label('connections.wizard.title.reauthorize')}. ${text('connections.wizard.reauthorize.intro')}`,
    `For Web, leave ${label('connections.wizard.secret')} empty to keep the stored secret; when the wizard says ${quoted('connections.wizard.secret.required')}, enter it.`,
    `Select ${label('connections.wizard.continue')}, then ${label('connections.signIn.open')}, and sign in as before.`,
    `| ${label('connections.reason.grantRejected')} | Re-authorize. |`,
    `| ${label('connections.reason.scopeMissing')} | Re-authorize and accept every permission on the consent screen. |`,
    `| ${label('connections.reason.clientRejected')} | Update the secret`,
    `| ${label('connections.reason.policyBlocked')} | Ask an administrator of the tenant`,
    `| ${label('connections.reason.keysMissing')} | Start CretFlow with the key ring`,
    // Troubleshooting
    `with what Microsoft said ("${said('connections.error.providerSaid')}")`,
    `| "${text('connections.signIn.expired')}" | Select ${label('connections.signIn.startAgain')}.`,
    `| "${text('connections.inactive.title')}" |`,
  ];

  const googleQuotes = [
    // Before you start
    `its step ${label('connections.wizard.step.details')} shows the redirect URI and the scopes for your instance, with a ${label('connections.copy')} button.`,
    `The wizard is under ${label('nav.connections')} > ${label('connections.add')} > ${label('connections.provider.google.short')} > ${label('connections.wizard.continue')}.`,
    // Consent screen
    `in its banner ${label('connections.google.consent.title')}: ${quoted('connections.google.consent.body', {
      personal: t('connections.google.consent.personal'),
      external: t('connections.google.consent.external'),
      production: t('connections.google.consent.production'),
    })}`,
    `CretFlow then shows ${label('connections.state.reauthorizationRequired')} every week`,
    `The wizard lists the same scopes under ${label('connections.google.setup.scopes')}, with ${quoted('connections.google.setup.sharedScopes', { scopes: ['openid', 'email'].join(t('connections.google.access.and')) })} beside the heading:`,
    `| ${label('connections.google.access.created')} (the default) |`,
    `| ${label('connections.google.access.owned')} |`,
    // Client
    `The wizard shows this as ${label('connections.google.setup.clientType')}:`,
    `The wizard names the place as ${quoted('connections.google.setup.where')}, as Google's help pages do.`,
    `In CretFlow, under ${label('nav.connections')}, select ${label('connections.action.secret')} in the menu of the connection.`,
    `Enter the value under ${label('connections.secret.secret')} and select ${label('connections.secret.save')}.`,
    `the connection shows ${label('connections.state.reauthorizationRequired')} with the reason ${label('connections.reason.clientRejected.google')}, and the attention list asks for a new secret. ${label('connections.action.secret')} is still the way out`,
    // Redirect URI
    `CretFlow shows it in the wizard, under ${label('connections.google.setup.title')}, as ${label('connections.google.setup.redirect')}.`,
    `| ${label('connections.google.redirect.public')} | \`https://cretflow.example.com/oauth/callback\` |`,
    `| ${label('connections.google.redirect.public')} | \`http://localhost:8080/oauth/callback\` |`,
    `| ${label('connections.google.redirect.localhost')} | \`http://localhost/cretflow/oauth/callback\` |`,
    `the wizard keeps the localhost redirect under ${label('connections.google.noHost')}, with the choice ${label('connections.google.redirect')}: ${label('connections.google.redirect.public')} or ${label('connections.google.redirect.localhost')}.`,
    // Calendar access
    `The wizard asks for it under ${label('connections.google.access')} and shows the scopes beside each choice:`,
    `- ${label('connections.google.access.created')}, preselected: the scope \`calendar.app.created\` only, "${part('connections.google.access.created.hint', 'the narrowest permission')}".`,
    `- ${label('connections.google.access.owned')}: the scopes \`calendar.events.owned\` and \`calendar.calendarlist.readonly\`.`,
    `the wizard marks your main calendar as ${quoted('connections.calendar.primary')}.`,
    `names the missing scope under ${label('connections.error.permissionMissing')}, and says ${quoted('connections.error.leaveTicked')}`,
    `A re-authorization keeps it (${quoted('connections.google.access.reauthorizeHint')})`,
    `${label('connections.action.remove')} in CretFlow deletes the stored tokens and the client secret;`,
    // Connect in CretFlow
    `In CretFlow, open ${label('nav.connections')} and select ${label('connections.add')}.`,
    `In step ${label('connections.wizard.step.provider')}, choose ${label('connections.provider.google.short')} (${quoted('connections.wizard.provider.google')}) and select ${label('connections.wizard.continue')}.`,
    `In step ${label('connections.wizard.step.details')}, the banner ${label('connections.google.consent.title')} comes first.`,
    `- ${label('connections.wizard.label')}: a name you will recognize in flows and activity, for example \`My Google\`;`,
    `- ${label('connections.google.client')} and ${label('connections.wizard.secret')} from the dialog **OAuth client created**;`,
    `- ${label('connections.google.access')}: the choice of [Calendar access](#calendar-access).`,
    `The panel ${label('connections.google.setup.title')} shows the ${label('connections.google.setup.clientType')}, the ${label('connections.google.setup.redirect')} with ${label('connections.copy')}, and the ${label('connections.google.setup.scopes')} for the access you chose.`,
    `Select ${label('connections.wizard.continue')}. CretFlow stores the connection, which shows ${label('connections.state.pending')} in the list until the first sign-in succeeds.`,
    `In step ${label('connections.wizard.step.signIn')}, select ${label('connections.google.signIn.open')}.`,
    `paste it under ${label('connections.paste.label')} and select ${label('connections.paste.complete')}.`,
    `Step ${label('connections.wizard.step.calendar')} chooses the target calendar:`,
    `- ${label('connections.google.access.created')}: enter the ${label('connections.calendar.name')} (${label('connections.calendar.defaultName')} is filled in;`,
    `and select ${label('connections.calendar.create')}. CretFlow creates the calendar in your account and makes it the target in the same step; the step then says ${quoted('connections.calendar.done.target', { name: t('connections.calendar.defaultName') })}`,
    `the step lists them under ${label('connections.calendar.legend.created')} instead: pick one and select ${label('connections.calendar.use')}, or select ${label('connections.calendar.another')} to name a new one.`,
    `- ${label('connections.google.access.owned')}: under ${label('connections.calendar.legend.owned')}, pick one and select ${label('connections.calendar.use')}.`,
    `- ${label('connections.calendar.skip')} leaves the connection without a target. Its row then says ${quoted('connections.target.none')} and offers ${label('connections.action.calendar')}.`,
    `Select ${label('connections.wizard.done')}. The list shows the connection as ${label('connections.state.connected')}.`,
    `the wizard shows ${label('connections.google.error.refused')} with Google's code`,
    `and ${label('connections.error.copyDetails')}, which copies the code, the explanation, the action and the permissions in one line.`,
    // The target calendar later
    `${label('connections.action.calendar')} in the menu of a Google connection opens the same step in a dialog:`,
    `- with ${label('connections.google.access.owned')}, it lists the calendars your account owns; pick one and select ${label('connections.calendar.use')};`,
    `- with ${label('connections.google.access.created')}, it lists the calendars CretFlow created; pick one and select ${label('connections.calendar.use')}, or select ${label('connections.calendar.another')}: "${part('connections.calendar.name.hint.replace', 'The new calendar replaces the current target.')}"`,
    // Re-authorization
    `it shows ${label('connections.state.reauthorizationRequired')} with a reason, and the attention list shows it.`,
    `The row then shows "${start('connections.state.grantEnds', 'date')}" with the date`,
    `In ${label('nav.connections')}, select ${label('connections.action.reauthorize')} on the connection.`,
    `The wizard opens as ${label('connections.wizard.title.reauthorize')} at ${label('connections.wizard.step.details')}, with the stored values filled in. ${part('connections.wizard.reauthorize.intro', 'Changes take effect only when the sign-in succeeds.')}`,
    `Leave ${label('connections.wizard.secret')} empty to keep the stored secret (${quoted('connections.google.secret.keep')}).`,
    `Select ${label('connections.wizard.continue')}, then ${label('connections.google.signIn.open')}, and sign in as before.`,
    `Change it later with ${label('connections.action.calendar')}.`,
    `| ${label('connections.reason.grantRejected')} | Re-authorize.`,
    `| ${label('connections.reason.scopeMissing')} | Re-authorize and leave every box ticked on the consent screen. |`,
    `| ${label('connections.reason.clientRejected.google')} | Update the secret`,
    `| ${label('connections.reason.policyBlocked')} | Ask the Google Workspace administrator to allow the client. |`,
    `| ${label('connections.reason.keysMissing')} | Start CretFlow with the key ring`,
    // Troubleshooting
    `with what Google said ("${said('connections.google.error.providerSaid')}")`,
    `with the button of the step ${label('connections.wizard.step.signIn')} (it reads ${label('connections.signIn.waiting')} while CretFlow waits for your return).`,
    `select ${label('connections.signIn.startAgain')} in the step, or ${label('connections.action.signIn')} on the connection's row.`,
    `The attention list says so: ${quoted('attention.testingHint')}`,
    // The Google screen gives its own advice for a missing permission in place of the server's action.
    `Missing: …" | ${text('connections.error.leaveTicked')} |`,
    `| "${text('connections.signIn.expired')}" | Select ${label('connections.signIn.startAgain')}.`,
    `| "${text('connections.inactive.title')}" |`,
    `The step ${label('connections.wizard.step.calendar')} and the dialog ${label('connections.calendar.title')} show what went wrong`,
    // Each row's advice after the end of the message it answers, so that it stays in that row; the messages are the
    // server's (SetupGuideMessagesTests).
    `Try again in a moment." | Select ${label('connections.retry')}. |`,
    `re-authorize the connection." | Select ${label('connections.retry')}; if it comes back, re-authorize. |`,
    `must be re-authorized." | Select ${label('connections.action.reauthorize')} ([Re-authorization](#re-authorization)). |`,
    `Authorize it first." | Select ${label('connections.action.signIn')}. |`,
    `Look in Google Calendar before you try again." | Select ${label('connections.calendar.openGoogle')} and look for the calendar. When it is not there, tick ${label('connections.calendar.looked')}; only then does ${label('connections.calendar.create')} work again. |`,
    `Find it in Google Calendar before you try again." | Delete that calendar in Google Calendar, tick ${label('connections.calendar.deleted')}, and create it again. |`,
    `Reload it and try again." | Select ${label('connections.retry')}; the list is read again. |`,
  ];

  // Bold texts of the pages that are not the wizard's: labels of Microsoft's and Google's consoles, the providers' own
  // values, the shape names of the Microsoft 365 page and its own emphasis. A bold text that is neither one of these
  // nor a label quoted above fails, so a new one is sorted out when it is written.
  const microsoft365NotTheWizards = [
    'bold',
    'Single-page application',
    'Settings',
    'Entra ID',
    'App registrations',
    'New registration',
    'Name',
    'Supported account types',
    'Single tenant only',
    'Register',
    'Web',
    'Mobile and desktop',
    'Mobile and desktop applications',
    'Manage',
    'Authentication',
    'Redirect URI configuration',
    'Add Redirect URI',
    'Select a platform to add redirect URI',
    'Redirect URI',
    'Front-channel logout URL',
    'Custom redirect URIs',
    'Configure',
    'API permissions',
    'Add a permission',
    'Microsoft Graph',
    'Delegated permissions',
    'Select permissions',
    'Add permissions',
    'Grant admin consent',
    'Certificates & secrets',
    'Client secrets',
    'Expires',
    'Add',
    'Value',
    'Secret ID',
  ];
  const googleNotTheWizards = [
    'bold',
    'The redirect',
    'The calendar access',
    'Testing',
    'Personal mode, project and client in one step.',
    'Select or create a Personal mode project',
    'Create a new project',
    'Select an Application type',
    'Web application',
    'Authorized redirect URIs',
    'Use this client for an AI-powered agent',
    'Personal',
    'A project of the usual kind.',
    'Menu',
    'IAM & Admin',
    'Create a Project',
    'Project Name',
    'Enable the Google Calendar API',
    'APIs & Services',
    'Library',
    'Google Workspace',
    'Google Calendar API',
    'Enable',
    'Google Auth platform',
    'Branding',
    'Audience',
    'Data Access',
    'Clients',
    'User type Personal.',
    'User type External, In production.',
    'Google Auth platform not configured yet',
    'Get Started',
    'App Information',
    'App name',
    'User support email',
    'Next',
    'External',
    'Contact Information',
    'Finish',
    'Publish app',
    'In production',
    'Internal',
    'Scopes.',
    'Add or Remove Scopes',
    'Update',
    'Save',
    'Manually add scopes',
    'Add to Table',
    'Create Client',
    'Name',
    'Authorized JavaScript origins',
    'Add URI',
    'Add Secret',
    'Disable',
    'The localhost redirect.',
    'Keep every box ticked.',
    'Removing the access.',
    'not yet verified',
  ];

  // Texts of the pages between quotation marks that are not the catalogue's, and so are held by the .NET tests: the
  // server's own refusals and the calendar step's messages (SetupGuideMessagesTests), the connectors' texts and their
  // troubleshooting tables (Microsoft365SetupGuideTests, GoogleSetupGuideTests); and words of a provider's own page. A
  // quoted text that is neither one of these nor quoted above fails, so a new one is sorted out when it is written.
  const ownRefusals = [
    'You signed in with another account than the one this connection uses.',
    'The provider answered for an account this connection cannot use: …',
    'Another connection already uses this account with the same client ID.',
    'The sign-in did not grant every permission CretFlow needs. Missing: …',
    'The provider issued no refresh token, so CretFlow could not keep the connection.',
  ];
  const microsoft365NotTheCatalogues = [
    ...ownRefusals,
    'Microsoft accepts an http redirect URI only for localhost. Give CretFlow an https public URL, or choose Mobile and desktop.',
    // Words of the troubleshooting table's actions
    'Mobile and desktop',
    'Web',
  ];
  const googleNotTheCatalogues = [
    ...ownRefusals,
    'Web application',
    "The client id of a Google OAuth client ends in .apps.googleusercontent.com, as the client's page in the Google Cloud console shows it.",
    "Google accepts an http redirect URI only for localhost, and CretFlow's public URL cretflow.example.com is not https.",
    'Google does not accept an IP address such as 192.0.2.1 in a redirect URI.',
    'Google accepts a redirect URI only on a host under a public top-level domain, and cretflow.home.arpa is not one.',
    'Google cannot be reached right now. Try again in a moment.',
    "Google refused CretFlow's access to the calendars. Try again; if this persists, re-authorize the connection.",
    'The connection must be re-authorized.',
    'The connection is not connected yet. Authorize it first.',
    'Google did not answer in a usable way, but it may have created the calendar all the same. Look in Google Calendar before you try again.',
    'Google created the calendar, but CretFlow could not store it. Find it in Google Calendar before you try again.',
    'Google created the calendar, but the connection changed while CretFlow stored it. Delete the calendar in Google Calendar and try again.',
    'The connection changed while this request ran. Reload it and try again.',
    // Google's own words, on its onboarding page
    'Some requested APIs could not be auto-enabled',
  ];

  const pages = [
    { name: 'Microsoft 365', page: guide, quotes: microsoft365Quotes, notTheWizards: microsoft365NotTheWizards, notTheCatalogues: microsoft365NotTheCatalogues },
    { name: 'Google', page: googleGuidePage, quotes: googleQuotes, notTheWizards: googleNotTheWizards, notTheCatalogues: googleNotTheCatalogues },
  ];

  it.each(microsoft365Quotes)('the Microsoft 365 guide quotes %s', (quote) => {
    expect(onOneLine(guide)).toContain(quote);
  });

  it.each(googleQuotes)('the Google guide quotes %s', (quote) => {
    expect(onOneLine(googleGuidePage)).toContain(quote);
  });

  it.each(pages)("the $name guide has no bold text that is neither a label quoted above nor listed as not the wizard's", ({ page, quotes, notTheWizards }) => {
    const quotedLabels = new Set(quotes.flatMap((quote) => boldTexts(quote)));
    const onThePage = boldTexts(page);

    expect([...new Set(onThePage.filter((bold) => !quotedLabels.has(bold) && !notTheWizards.includes(bold)))]).toEqual([]);
    expect(notTheWizards.filter((bold) => !onThePage.includes(bold))).toEqual([]);
  });

  it.each(pages)('the $name guide has no text between quotation marks that is neither quoted above nor listed as held elsewhere', ({ page, quotes, notTheCatalogues }) => {
    const quotedAbove = (quotation: string) => quotes.some((quote) => quote.includes(`"${quotation}"`) || quote.includes(`“${quotation}”`));
    const onThePage = quotedTexts(page);

    expect([...new Set(onThePage.filter((quotation) => !quotedAbove(quotation) && !notTheCatalogues.includes(quotation)))]).toEqual([]);
    expect(notTheCatalogues.filter((quotation) => !onThePage.includes(quotation))).toEqual([]);
  });
});

// The wizard names the place of a Google OAuth client as Google's help pages lead there today (S-053): Google Auth
// platform, then Clients, and no longer APIs and services and Credentials.
describe("the wizard's way to an OAuth client in Google's console", () => {
  it('is the one of Google Auth platform, in every text about Google', () => {
    const aboutGoogle = Object.entries(en).filter(([key]) => key.startsWith('connections.google.') || key.endsWith('.google'));

    expect(aboutGoogle.filter(([, value]) => /APIs (and|&) services|Credentials/i.test(value))).toEqual([]);
    expect(t('connections.google.setup.where')).toContain('Google Auth platform → Clients');
    expect(t('connections.secret.intro.google')).toContain('(Google Auth platform → Clients)');
  });
});
