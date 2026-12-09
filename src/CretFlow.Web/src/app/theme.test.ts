import { describe, expect, it } from 'vitest';
import { applyThemeChoice, readThemeChoice, saveThemeChoice, themeFor, themeStorageKey } from './theme';

function throwingStorage(): Storage {
  const fail = () => {
    throw new Error('Storage is blocked');
  };
  return { getItem: fail, setItem: fail, removeItem: fail } as unknown as Storage;
}

describe('theme', () => {
  it('readThemeChoice_NothingStored_FollowsTheSystem', () => {
    // Act
    const choice = readThemeChoice(window.localStorage);

    // Assert
    expect(choice).toBe('system');
  });

  it.each(['light', 'dark'] as const)('readThemeChoice_%sStored_ReturnsIt', (stored) => {
    // Arrange
    window.localStorage.setItem(themeStorageKey, stored);

    // Act
    const choice = readThemeChoice(window.localStorage);

    // Assert
    expect(choice).toBe(stored);
  });

  it('readThemeChoice_UnknownValueStored_FollowsTheSystem', () => {
    // Arrange
    window.localStorage.setItem(themeStorageKey, 'sepia');

    // Act
    const choice = readThemeChoice(window.localStorage);

    // Assert
    expect(choice).toBe('system');
  });

  it('readThemeChoice_StorageBlocked_FollowsTheSystem', () => {
    // Act
    const choice = readThemeChoice(throwingStorage());

    // Assert
    expect(choice).toBe('system');
  });

  it('saveThemeChoice_SystemAfterDark_ForgetsTheChoice', () => {
    // Arrange
    saveThemeChoice('dark', window.localStorage);

    // Act
    saveThemeChoice('system', window.localStorage);

    // Assert
    expect(window.localStorage.getItem(themeStorageKey)).toBeNull();
  });

  it('saveThemeChoice_StorageBlocked_DoesNotThrow', () => {
    // Act
    const save = () => saveThemeChoice('dark', throwingStorage());

    // Assert
    expect(save).not.toThrow();
  });

  it('applyThemeChoice_Choice_SetsOrClearsTheRootAttribute', () => {
    // Arrange
    const root = document.createElement('html');

    // Act
    applyThemeChoice('dark', root);
    const afterDark = root.dataset.theme;
    applyThemeChoice('system', root);

    // Assert
    expect(afterDark).toBe('dark');
    expect(root.dataset.theme).toBeUndefined();
  });

  it.each([
    ['system', true, 'dark'],
    ['system', false, 'light'],
    ['light', true, 'light'],
    ['dark', false, 'dark'],
  ] as const)('themeFor_%sWithSystemDark%s_Returns%s', (choice, systemPrefersDark, theme) => {
    // Act
    const result = themeFor(choice, systemPrefersDark);

    // Assert
    expect(result).toBe(theme);
  });
});
