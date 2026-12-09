import { useEffect, useId, useRef, useState } from 'react';
import type { Owner } from '../api/session';
import { t, type MessageKey } from '../messages/messages';
import { Icon, type IconName } from './Icon';
import { Link } from './Link';
import { useTheme, type ThemeChoice } from './theme';

const themeChoices: { choice: ThemeChoice; icon: IconName; label: MessageKey }[] = [
  { choice: 'light', icon: 'sun', label: 'owner.theme.light' },
  { choice: 'dark', icon: 'moon', label: 'owner.theme.dark' },
  { choice: 'system', icon: 'monitor', label: 'owner.theme.system' },
];

export function initialsOf(name: string): string {
  return name
    .split(/\s+/)
    .filter((word) => word !== '')
    .slice(0, 2)
    .map((word) => word[0].toUpperCase())
    .join('');
}

export function OwnerMenu({ owner }: { owner: Owner }) {
  const [open, setOpen] = useState(false);
  const { choice, choose } = useTheme();
  const wrap = useRef<HTMLDivElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const menuId = useId();

  useEffect(() => {
    if (!open) {
      return;
    }

    wrap.current?.querySelector<HTMLElement>('.menu button, .menu a')?.focus();
    const closeOutside = (event: PointerEvent) => {
      if (!wrap.current?.contains(event.target as Node)) {
        setOpen(false);
      }
    };
    const closeOnEscape = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setOpen(false);
        toggle.current?.focus();
      }
    };
    document.addEventListener('pointerdown', closeOutside);
    document.addEventListener('keydown', closeOnEscape);
    return () => {
      document.removeEventListener('pointerdown', closeOutside);
      document.removeEventListener('keydown', closeOnEscape);
    };
  }, [open]);

  return (
    <div className="menu-wrap" ref={wrap}>
      <button
        ref={toggle}
        type="button"
        className="avatar"
        aria-expanded={open}
        aria-controls={menuId}
        aria-label={t('owner.menu', { name: owner.displayName })}
        onClick={() => setOpen(!open)}
      >
        {initialsOf(owner.displayName)}
      </button>
      {open ? (
        <div className="menu" id={menuId}>
          <div className="who">
            <b>{owner.displayName}</b>
            <span>{t('owner.role', { userName: owner.userName })}</span>
          </div>
          <div className="menu-label" id={`${menuId}-theme`}>
            {t('owner.theme')}
          </div>
          <div className="segmented" role="group" aria-labelledby={`${menuId}-theme`}>
            {themeChoices.map((option) => (
              <button key={option.choice} type="button" aria-pressed={choice === option.choice} onClick={() => choose(option.choice)}>
                <Icon name={option.icon} size="xs" /> {t(option.label)}
              </button>
            ))}
          </div>
          <hr />
          <Link href="/settings" onClick={() => setOpen(false)}>
            <Icon name="settings" size="sm" />
            {t('nav.settings')}
          </Link>
        </div>
      ) : null}
    </div>
  );
}
