import { useCallback, useSyncExternalStore } from 'react';

export type ThemeChoice = 'light' | 'dark' | 'system';
export type Theme = 'light' | 'dark';

export const themeStorageKey = 'cretflow:theme';
const darkQuery = '(prefers-color-scheme: dark)';
const listeners = new Set<() => void>();

// The choice lives in the browser only; without one, or without storage, the system decides.
export function readThemeChoice(storage: Storage | undefined = safeLocalStorage()): ThemeChoice {
  const stored = readItem(storage);
  return stored === 'light' || stored === 'dark' ? stored : 'system';
}

export function saveThemeChoice(choice: ThemeChoice, storage: Storage | undefined = safeLocalStorage()): void {
  if (storage === undefined) {
    return;
  }

  try {
    if (choice === 'system') {
      storage.removeItem(themeStorageKey);
    } else {
      storage.setItem(themeStorageKey, choice);
    }
  } catch {
    // Storage can be full or blocked; the choice then lasts for this page only.
  }
}

export function applyThemeChoice(choice: ThemeChoice, root: HTMLElement = document.documentElement): void {
  if (choice === 'system') {
    delete root.dataset.theme;
  } else {
    root.dataset.theme = choice;
  }
}

export function themeFor(choice: ThemeChoice, systemPrefersDark: boolean): Theme {
  if (choice !== 'system') {
    return choice;
  }

  return systemPrefersDark ? 'dark' : 'light';
}

export function chooseTheme(choice: ThemeChoice): void {
  saveThemeChoice(choice);
  applyThemeChoice(choice);
  notify();
}

export function useTheme(): { choice: ThemeChoice; theme: Theme; choose: (choice: ThemeChoice) => void } {
  const choice = useSyncExternalStore(subscribe, () => readThemeChoice());
  const systemPrefersDark = useSyncExternalStore(subscribe, () => window.matchMedia(darkQuery).matches);
  const choose = useCallback((next: ThemeChoice) => chooseTheme(next), []);
  return { choice, theme: themeFor(choice, systemPrefersDark), choose };
}

function subscribe(listener: () => void): () => void {
  const query = window.matchMedia(darkQuery);
  listeners.add(listener);
  query.addEventListener('change', listener);
  return () => {
    listeners.delete(listener);
    query.removeEventListener('change', listener);
  };
}

function notify(): void {
  for (const listener of listeners) {
    listener();
  }
}

function safeLocalStorage(): Storage | undefined {
  try {
    return window.localStorage;
  } catch {
    return undefined;
  }
}

function readItem(storage: Storage | undefined): string | null {
  try {
    return storage?.getItem(themeStorageKey) ?? null;
  } catch {
    return null;
  }
}
