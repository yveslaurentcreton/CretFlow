import { describe, expect, it } from 'vitest';
import connectionsPage from '../../../../../docs/connections.md?raw';
import googleGuidePage from '../../../../../docs/google-setup.md?raw';
import guide from '../../../../../docs/microsoft365-setup.md?raw';
import { t } from '../../messages/messages';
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

// What the pages quote from the wizard is what the wizard shows (S-058): a label in bold, a sentence between quotation
// marks. A page breaks its lines where it likes and writes the apostrophe as ', where the catalogue has ’.
describe('the texts the pages quote from the wizard', () => {
  const onOneLine = (markdown: string) => markdown.replace(/\s+/g, ' ');
  const asThePagesWriteIt = (text: string) => text.replaceAll('’', "'");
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

  it('gives the reason for a dedicated calendar in the words of the calendar step', () => {
    const lastSentence = (text: string) => text.slice(text.lastIndexOf('. ') + 2);
    const reason = lastSentence(t('connections.calendar.intro.owned'));

    expect(lastSentence(t('connections.calendar.menuIntro.owned'))).toBe(reason);
    expect(google).toContain(reason);
  });
});
