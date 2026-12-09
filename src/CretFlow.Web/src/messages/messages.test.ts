import { describe, expect, it } from 'vitest';
import en from './en.json';
import { t } from './messages';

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

  it('catalogue_EveryEntry_IsNonEmptyText', () => {
    // Act
    const empty = Object.entries(en).filter(([, text]) => typeof text !== 'string' || text.trim() === '');

    // Assert
    expect(empty).toEqual([]);
  });
});
