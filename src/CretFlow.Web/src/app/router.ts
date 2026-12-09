import { useSyncExternalStore, type MouseEvent as ReactMouseEvent } from 'react';

export type Screen = 'overview' | 'flows' | 'connections' | 'activity' | 'settings' | 'not-found';

const screensBySection: Record<string, Screen> = {
  flows: 'flows',
  connections: 'connections',
  activity: 'activity',
  settings: 'settings',
};

const listeners = new Set<() => void>();

// A path's first segment picks the screen, so deep links such as /flows/contoso open their section.
export function screenFor(pathname: string): Screen {
  const section = pathname.split('/').find((segment) => segment !== '');
  if (section === undefined) {
    return 'overview';
  }

  return screensBySection[section] ?? 'not-found';
}

export function pathFor(screen: Exclude<Screen, 'not-found'>): string {
  return screen === 'overview' ? '/' : `/${screen}`;
}

export function navigate(path: string): void {
  if (path === window.location.pathname) {
    return;
  }

  window.history.pushState(null, '', path);
  notify();
}

export function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  if (listeners.size === 1) {
    window.addEventListener('popstate', notify);
  }

  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) {
      window.removeEventListener('popstate', notify);
    }
  };
}

export function usePathname(): string {
  return useSyncExternalStore(subscribe, () => window.location.pathname);
}

// A plain left click stays in the app; a click with a modifier key opens the link as the browser would.
export function isInAppClick(event: MouseEvent | ReactMouseEvent): boolean {
  return event.button === 0 && !event.defaultPrevented && !event.metaKey && !event.ctrlKey && !event.shiftKey && !event.altKey;
}

function notify(): void {
  for (const listener of listeners) {
    listener();
  }
}
