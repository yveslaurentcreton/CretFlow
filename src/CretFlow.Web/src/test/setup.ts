import { afterEach } from 'vitest';

// jsdom has no matchMedia; tests set the system theme through setSystemPrefersDark.
type Listener = (event: MediaQueryListEvent) => void;
const listeners = new Set<Listener>();
let prefersDark = false;

export function setSystemPrefersDark(value: boolean): void {
  prefersDark = value;
  for (const listener of listeners) {
    listener({ matches: value } as MediaQueryListEvent);
  }
}

window.matchMedia = (query: string) =>
  ({
    get matches() {
      return query === '(prefers-color-scheme: dark)' && prefersDark;
    },
    media: query,
    addEventListener: (_type: string, listener: Listener) => listeners.add(listener),
    removeEventListener: (_type: string, listener: Listener) => listeners.delete(listener),
  }) as unknown as MediaQueryList;

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

afterEach(() => {
  prefersDark = false;
  listeners.clear();
  window.localStorage.clear();
  delete document.documentElement.dataset.theme;
  window.history.replaceState(null, '', '/');
});
