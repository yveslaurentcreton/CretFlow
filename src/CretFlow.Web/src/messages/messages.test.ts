import { describe, expect, it } from 'vitest';
import en from './en.json';
import { t } from './messages';

// The product's sources, tests and their setup left out: a key only a test names is not used.
const sources = Object.entries(import.meta.glob<string>(['../**/*.{ts,tsx}', '!../**/*.test.{ts,tsx}', '!../test/**'], { query: '?raw', import: 'default', eager: true }));

describe('messages', () => {
  it('t_PlaceholderWithValue_FillsIt', () => {
    // Act
    const text = t('app.title', { page: 'Flows' });

    // Assert
    expect(text).toBe('CretFlow · Flows');
  });

  it('t_PlaceholderWithoutValue_LeavesItVisible', () => {
    // Act
    const text = t('app.title');

    // Assert
    expect(text).toBe('CretFlow · {page}');
  });

  // S-056: a key no source names is refused, so that none stays behind when the last screen that used it goes, as
  // "attention.providerCode" did. t() takes a MessageKey, so a source names a key whole, as a literal; a key built from a
  // literal prefix and a part ('flows.state.' + state, `flows.state.${state}`) counts as named by that prefix, so such a
  // key is never refused. The search is over the text, so a key that only a comment names counts as named.
  it('catalogue_EveryKey_IsNamedByASourceOfTheProduct', () => {
    // Arrange
    const text = sources.map(([, source]) => source).join('\n');
    const prefixes = [...text.matchAll(/['"`]([a-z][\w.]*\.)['"`]\s*\+|`([a-z][\w.]*\.)\$\{/g)].map((match) => match[1] ?? match[2]);

    // Act
    const unnamed = Object.keys(en).filter(
      (key) => !['\'', '"', '`'].some((quote) => text.includes(`${quote}${key}${quote}`)) && !prefixes.some((prefix) => key.startsWith(prefix)),
    );

    // Assert
    expect(sources.length).toBeGreaterThan(50);
    expect(unnamed).toEqual([]);
  });

  it('catalogue_EveryEntry_IsNonEmptyText', () => {
    // Act
    const empty = Object.entries(en).filter(([, text]) => typeof text !== 'string' || text.trim() === '');

    // Assert
    expect(empty).toEqual([]);
  });
});
