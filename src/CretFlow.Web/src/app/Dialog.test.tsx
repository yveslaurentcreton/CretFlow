import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { t } from '../messages/messages';
import { Dialog } from './Dialog';

// The modal's keys also work when the focus is outside it, as after a click beside the dialog (S-042 review).

let root: Root | undefined;
let container: HTMLElement | undefined;

async function renderDialog(onClose: () => void) {
  container = document.createElement('div');
  document.body.append(container);
  root = createRoot(container);
  await act(async () =>
    root?.render(
      <Dialog title={t('connections.wizard.title.add')} onClose={onClose}>
        {() => (
          <div className="body">
            <input aria-label={t('connections.wizard.label')} />
            <button type="button">{t('connections.cancel')}</button>
          </div>
        )}
      </Dialog>,
    ),
  );
}

async function press(key: string, shift = false) {
  await act(async () => document.body.dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey: shift, bubbles: true, cancelable: true })));
}

afterEach(() => {
  act(() => root?.unmount());
  container?.remove();
  document.body.innerHTML = '';
});

describe('Dialog', () => {
  it('escape_FocusOutsideTheDialog_ClosesIt', async () => {
    // Arrange
    const onClose = vi.fn();
    await renderDialog(onClose);
    (document.activeElement as HTMLElement | null)?.blur();

    // Act
    await press('Escape');

    // Assert
    expect(document.activeElement).toBe(document.body);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('tab_FocusOutsideTheDialog_MovesTheFocusInsideIt', async () => {
    // Arrange
    await renderDialog(() => {});
    (document.activeElement as HTMLElement | null)?.blur();

    // Act
    await press('Tab');
    const afterTab = document.activeElement?.getAttribute('aria-label');
    (document.activeElement as HTMLElement | null)?.blur();
    await press('Tab', true);
    const afterShiftTab = document.activeElement?.textContent;

    // Assert: the first control is the close button of the header, the last the body's button.
    expect(afterTab).toBe('Close');
    expect(afterShiftTab).toBe('Cancel');
  });

  it('escape_FocusInsideTheDialog_ClosesItOnce', async () => {
    // Arrange
    const onClose = vi.fn();
    await renderDialog(onClose);
    const input = document.querySelector('input') as HTMLInputElement;
    input.focus();

    // Act
    await act(async () => input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true })));

    // Assert
    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
