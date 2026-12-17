import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { Problem } from '../../api/connections';
import { guideUrl, useDocsBase, type GuidePage } from '../../app/docs';
import { Icon } from '../../app/Icon';
import { t } from '../../messages/messages';
import { guideSectionNames, whatToAskSection } from './values';

// The instance does not hold the lease (REQ-044): the problem's own title and detail, and a way to ask again.
export function InactiveNotice({ problem, onRetry, busy }: { problem: Problem; onRetry: () => void; busy: boolean }) {
  return (
    <div className="banner danger notice-block" role="alert">
      <Icon name="alert" />
      <div className="grow">
        <b>{problem.title ?? t('connections.inactive.title')}</b>
        {problem.detail === null ? null : <p>{problem.detail}</p>}
      </div>
      <button type="button" className="btn sm" onClick={onRetry} disabled={busy}>
        <Icon name="refresh" size="xs" />
        {t('connections.retry')}
      </button>
    </div>
  );
}

// A request that got no usable answer: the shell's message and a way to try again.
export function FailedNotice({ onRetry, busy }: { onRetry: () => void; busy: boolean }) {
  return (
    <div className="banner danger notice-block" role="alert">
      <Icon name="alert" />
      <div className="grow">
        <b>{t('app.unavailable.title')}</b>
        <p>{t('app.unavailable.body')}</p>
      </div>
      <button type="button" className="btn sm" onClick={onRetry} disabled={busy}>
        <Icon name="refresh" size="xs" />
        {t('app.unavailable.retry')}
      </button>
    </div>
  );
}

// Copies a text that holds nothing secret, and says so in a live region when it worked. While it says so, the button
// keeps the width it had: "Copied" is shorter than a long label, and a row of buttons that wrapped would move.
export function CopyButton({ text, label, describedBy }: { text: string; label: string; describedBy?: string }) {
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle');
  const [width, setWidth] = useState(0);
  const reset = useRef<number | undefined>(undefined);

  useEffect(() => () => window.clearTimeout(reset.current), []);

  const copy = async (button: HTMLButtonElement) => {
    window.clearTimeout(reset.current);
    const shown = button.getBoundingClientRect().width;
    try {
      await navigator.clipboard.writeText(text);
      setWidth(shown);
      setState('copied');
    } catch {
      setState('failed');
    }

    reset.current = window.setTimeout(() => setState('idle'), 2500);
  };

  return (
    <>
      <button
        type="button"
        className="btn sm"
        style={state === 'copied' && width > 0 ? { minWidth: width } : undefined}
        onClick={(event) => void copy(event.currentTarget)}
        aria-describedby={describedBy}
      >
        <Icon name={state === 'copied' ? 'check' : 'copy'} size="xs" />
        <span>{state === 'copied' ? t('connections.copied') : label}</span>
      </button>
      <span className="sr-only" role="status">
        {state === 'copied' ? t('connections.copied') : state === 'failed' ? t('connections.copyFailed') : ''}
      </span>
      {state === 'failed' ? <span className="hint copy-failed">{t('connections.copyFailed')}</span> : null}
    </>
  );
}

// A link to a section of a provider's setup guide of the installed version, in a new tab: the Microsoft 365 guide
// unless the Google one is named.
export function GuideLink({ section, page = 'microsoft365-setup.md', children }: { section: string | null; page?: GuidePage; children: ReactNode }) {
  const base = useDocsBase();
  return (
    <a href={guideUrl(base, page, section)} target="_blank" rel="noopener noreferrer">
      {children}
    </a>
  );
}

export function guideSectionName(section: string): string {
  const key = guideSectionNames[section];
  return key === undefined ? section : t(key);
}

// What to ask the tenant's administrator when the tenant does not let the owner do it themselves. The permissions come
// from the server's setup facts.
export function AskIt({ open, permissions }: { open: boolean; permissions: string[] }) {
  return (
    <details className="more ask-it" open={open}>
      <summary>{t('connections.askIt.title')}</summary>
      <ul className="ask">
        <li>
          <b>{t('connections.askIt.registration.title')}</b>
          {t('connections.askIt.registration.body')}
        </li>
        <li>
          <b>{t('connections.askIt.consent.title')}</b>
          {t('connections.askIt.consent.body', { permissions: permissions.join(', ') })}
        </li>
        <li>
          <b>{t('connections.askIt.conditionalAccess.title')}</b>
          {t('connections.askIt.conditionalAccess.body')}
        </li>
        <li>
          <b>{t('connections.askIt.assignment.title')}</b>
          {t('connections.askIt.assignment.body')}
        </li>
      </ul>
      <p className="hint">
        {t('connections.askIt.refuse')}{' '}
        <GuideLink section={whatToAskSection}>{t('connections.askIt.guide')}</GuideLink>
      </p>
    </details>
  );
}

export function FieldError({ id, message }: { id: string; message: string | undefined }) {
  if (message === undefined) {
    return null;
  }

  return (
    <div className="field-error" id={id} role="alert">
      <Icon name="alert" size="xs" />
      <span>{message}</span>
    </div>
  );
}

// A long address or scope that may wrap only after a slash (and, for a scope, after a dot), never inside a word.
export function Breakable({ text, dots = false }: { text: string; dots?: boolean }) {
  // A break after a single "/" (not inside "//"), and after "." for scopes, when more follows. Written without a
  // lookbehind, which Safari before 16.4 cannot parse.
  const parts: string[] = [];
  let start = 0;
  for (let index = 1; index < text.length; index++) {
    const before = text[index - 1];
    const after = text[index];
    const slash = before === '/' && index >= 2 && text[index - 2] !== '/';
    if (after !== '/' && (slash || (dots && before === '.'))) {
      parts.push(text.slice(start, index));
      start = index;
    }
  }

  parts.push(text.slice(start));
  return (
    <>
      {parts.map((part, index) => (
        <span key={index}>
          {index === 0 ? null : <wbr />}
          {part}
        </span>
      ))}
    </>
  );
}

// A catalogue text with {placeholders} filled by elements, such as words in bold.
export function Rich({ text, parts }: { text: string; parts: Record<string, ReactNode> }) {
  const pieces = text.split(/(\{\w+\})/);
  return (
    <>
      {pieces.map((piece, index) => {
        const name = /^\{(\w+)\}$/.exec(piece)?.[1];
        return <span key={index}>{name !== undefined && name in parts ? parts[name] : piece}</span>;
      })}
    </>
  );
}
