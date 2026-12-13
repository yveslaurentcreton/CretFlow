import { useSyncExternalStore, type MouseEvent as ReactMouseEvent } from 'react';

export type Screen = 'overview' | 'flows' | 'connections' | 'activity' | 'settings' | 'account' | 'not-found';

const screensBySection: Record<string, Screen> = {
  flows: 'flows',
  connections: 'connections',
  activity: 'activity',
  settings: 'settings',
};

const listeners = new Set<() => void>();

const accountPath = '/settings/account';

// A path's first segment picks the screen, so deep links such as /flows/contoso open their section.
export function screenFor(pathname: string): Screen {
  const segments = pathname.split('/').filter((segment) => segment !== '');
  if (segments.length === 0) {
    return 'overview';
  }

  if (segments.length === 2 && `/${segments.join('/')}` === accountPath) {
    return 'account';
  }

  return screensBySection[segments[0]] ?? 'not-found';
}

// The flows section's own routes: the list, the template form and one flow's page.
export type FlowRoute = { kind: 'list' } | { kind: 'new' } | { kind: 'flow'; id: string } | { kind: 'unknown' };

const flowPath = /^\/flows\/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\/?$/i;

export function flowRouteFor(pathname: string): FlowRoute {
  if (/^\/flows\/?$/.test(pathname)) {
    return { kind: 'list' };
  }

  if (/^\/flows\/new\/?$/.test(pathname)) {
    return { kind: 'new' };
  }

  const id = flowPath.exec(pathname)?.[1];
  return id === undefined ? { kind: 'unknown' } : { kind: 'flow', id: id.toLowerCase() };
}

export function pathFor(screen: Exclude<Screen, 'not-found'>): string {
  switch (screen) {
    case 'overview':
      return '/';
    case 'account':
      return accountPath;
    default:
      return `/${screen}`;
  }
}

export function navigate(path: string): void {
  if (path === window.location.pathname) {
    return;
  }

  window.history.pushState(null, '', path);
  notify();
}

// Replaces the current address without a history entry, for example to take out a query once it was read.
export function replace(path: string): void {
  if (path === `${window.location.pathname}${window.location.search}`) {
    return;
  }

  window.history.replaceState(null, '', path);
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
