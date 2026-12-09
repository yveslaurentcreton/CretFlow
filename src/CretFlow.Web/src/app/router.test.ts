import { describe, expect, it, vi } from 'vitest';
import { navigate, pathFor, screenFor, subscribe } from './router';

describe('router', () => {
  it.each([
    ['/', 'overview'],
    ['/flows', 'flows'],
    ['/flows/', 'flows'],
    ['/flows/00000000-0000-0000-0000-000000000001', 'flows'],
    ['/connections', 'connections'],
    ['/activity', 'activity'],
    ['/settings', 'settings'],
    ['/settings/account', 'account'],
    ['/settings/other', 'settings'],
    ['/invitations', 'not-found'],
    ['/api', 'not-found'],
  ])('screenFor_%s_Returns%s', (pathname, screen) => {
    // Act
    const result = screenFor(pathname);

    // Assert
    expect(result).toBe(screen);
  });

  it('pathFor_EachScreen_LeadsBackToThatScreen', () => {
    // Arrange
    const screens = ['overview', 'flows', 'connections', 'activity', 'settings', 'account'] as const;

    // Act
    const roundTrips = screens.map((screen) => screenFor(pathFor(screen)));

    // Assert
    expect(roundTrips).toEqual(screens);
  });

  it('navigate_NewPath_PushesAHistoryEntryAndNotifies', () => {
    // Arrange
    const listener = vi.fn();
    const unsubscribe = subscribe(listener);
    const entriesBefore = window.history.length;

    // Act
    navigate('/connections');
    unsubscribe();

    // Assert
    expect(window.location.pathname).toBe('/connections');
    expect(window.history.length).toBe(entriesBefore + 1);
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('navigate_CurrentPath_AddsNoHistoryEntry', () => {
    // Arrange
    window.history.replaceState(null, '', '/flows');
    const listener = vi.fn();
    const unsubscribe = subscribe(listener);
    const entriesBefore = window.history.length;

    // Act
    navigate('/flows');
    unsubscribe();

    // Assert
    expect(window.history.length).toBe(entriesBefore);
    expect(listener).not.toHaveBeenCalled();
  });

  it('subscribe_BrowserBackOrForward_Notifies', () => {
    // Arrange
    const listener = vi.fn();
    const unsubscribe = subscribe(listener);

    // Act
    window.dispatchEvent(new PopStateEvent('popstate'));
    unsubscribe();
    window.dispatchEvent(new PopStateEvent('popstate'));

    // Assert
    expect(listener).toHaveBeenCalledTimes(1);
  });
});
