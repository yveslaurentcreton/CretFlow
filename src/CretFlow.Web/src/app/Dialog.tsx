import { useEffect, useId, useLayoutEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { t } from '../messages/messages';
import { Icon } from './Icon';

const focusableSelector = [
  'a[href]',
  'button:not([disabled])',
  'input:not([disabled]):not([type="hidden"])',
  'select:not([disabled])',
  'textarea:not([disabled])',
  'summary',
  '[tabindex]:not([tabindex="-1"])',
].join(', ');

export function focusableIn(element: HTMLElement): HTMLElement[] {
  return [...element.querySelectorAll<HTMLElement>(focusableSelector)].filter((candidate) => !candidate.closest('[hidden], details:not([open]) > :not(summary)'));
}

type DialogProps = {
  title: string;
  badge?: string;
  onClose: () => void;
  // The control that opened the dialog gets the focus back when it closes; by default the element focused at opening.
  opener?: HTMLElement | null;
  size?: 'wide' | 'narrow';
  children: (titleId: string) => ReactNode;
};

// A modal dialog: labelled by its title, the focus stays inside while it is open, Escape and the close button close
// it, and the focus returns to the control that opened it.
export function Dialog({ title, badge, onClose, opener, size = 'wide', children }: DialogProps) {
  const titleId = useId();
  const dialog = useRef<HTMLDivElement>(null);
  const returnTo = useRef<HTMLElement | null>(null);
  const close = useRef(onClose);

  useLayoutEffect(() => {
    close.current = onClose;
  });

  useEffect(() => {
    returnTo.current = opener ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null);
    const element = dialog.current;
    if (element !== null) {
      const first = element.querySelector<HTMLElement>('[data-autofocus]') ?? focusableIn(element.querySelector('.body') ?? element)[0];
      (first ?? element).focus();
    }

    return () => {
      const target = returnTo.current;
      if (target !== null && target.isConnected) {
        target.focus();
      }
    };
    // The opener is read once, when the dialog opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const keepFocusInside = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'Escape') {
      event.stopPropagation();
      close.current();
      return;
    }

    if (event.key !== 'Tab' || dialog.current === null) {
      return;
    }

    const focusable = focusableIn(dialog.current);
    if (focusable.length === 0) {
      event.preventDefault();
      return;
    }

    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    const active = document.activeElement;
    if (event.shiftKey && (active === first || !dialog.current.contains(active))) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && (active === last || !dialog.current.contains(active))) {
      event.preventDefault();
      first.focus();
    }
  };

  return createPortal(
    <div className="scrim">
      <div
        ref={dialog}
        className={size === 'narrow' ? 'dialog narrow' : 'dialog'}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        onKeyDown={keepFocusInside}
      >
        <header>
          <h2 id={titleId}>{title}</h2>
          {badge === undefined ? null : <span className="badge neutral plain">{badge}</span>}
          <span className="spacer" />
          <button type="button" className="btn ghost icon sm" aria-label={t('dialog.close')} onClick={() => close.current()}>
            <Icon name="x" size="sm" />
          </button>
        </header>
        {children(titleId)}
      </div>
    </div>,
    document.body,
  );
}
