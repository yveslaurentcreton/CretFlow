import { describe, expect, it } from 'vitest';
import guide from '../../../../../docs/microsoft365-setup.md?raw';
import { guideSectionNames, whatToAskSection } from './values';

// Every section of the Microsoft 365 setup guide that the screen links to is a heading of the guide (S-017). The
// sections the server sends come from Microsoft365GuideSections, which the connector tests check against the same page.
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

// Sections written as a literal in a GuideLink of the screen, such as <GuideLink section="registration">.
function literalSections(): string[] {
  return Object.values(sources).flatMap((source) => [...source.matchAll(/<GuideLink\s+section="([^"]+)"/g)].map((match) => match[1]));
}

describe('the Microsoft 365 setup guide', () => {
  const anchors = headingAnchors(guide);

  it('has a heading for every section the screen names or links to', () => {
    const sections = new Set([...Object.keys(guideSectionNames), whatToAskSection, ...literalSections()]);

    expect(literalSections()).toContain('registration');
    expect([...sections].filter((section) => !anchors.has(section))).toEqual([]);
  });

  it('is read with the anchors GitHub gives its headings', () => {
    expect(anchors).toContain('what-to-ask-the-clients-it');
    expect(anchors).toContain('re-authorization');
  });
});
