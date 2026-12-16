import { Fragment, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { backUpNow, getVersion, type Backup } from '../api/settings';
import { guideUrl, useDocsBase } from '../app/docs';
import { Icon } from '../app/Icon';
import { formatMoment } from '../messages/format';
import { t } from '../messages/messages';

export function Settings({ onSessionEnded }: { onSessionEnded: () => void }) {
  const [version, setVersion] = useState<string | null>();

  useEffect(() => {
    let current = true;
    getVersion().then(
      (answer) => current && setVersion(answer.version),
      () => current && setVersion(null),
    );
    return () => {
      current = false;
    };
  }, []);

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('nav.settings')}</h1>
          <p>{t('screen.settings.intro')}</p>
        </div>
      </div>
      <div className="settings">
        <Backups onSessionEnded={onSessionEnded} />
        <section className="card set-section">
          <header>
            <h2>{t('settings.about.title')}</h2>
          </header>
          <dl className="kv">
            <dt>{t('settings.about.version')}</dt>
            <dd>{version === null ? t('settings.about.unknown') : version}</dd>
          </dl>
        </section>
      </div>
    </div>
  );
}

type BackupState = { kind: 'idle' } | { kind: 'writing' } | { kind: 'written'; backup: Backup } | { kind: 'failed' } | { kind: 'unconfirmed' };

// Where the backups are kept, and "Back up now". The result stands in a status region that is on the page from the
// start, so assistive technology announces it; a failure is an alert. While a backup is written the action stays
// focusable and only ignores a click, so the keyboard focus stays where it is.
function Backups({ onSessionEnded }: { onSessionEnded: () => void }) {
  const [state, setState] = useState<BackupState>({ kind: 'idle' });
  const writing = useRef(false);
  const mounted = useRef(true);
  const id = useId();
  const guide = guideUrl(useDocsBase(), 'backup-and-restore.md', null);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // One backup at a time: a second click while one is written sends nothing.
  const backUp = async () => {
    if (writing.current) {
      return;
    }

    writing.current = true;
    setState({ kind: 'writing' });
    const outcome = await backUpNow();
    writing.current = false;
    if (!mounted.current) {
      return;
    }

    switch (outcome.kind) {
      case 'written':
        setState({ kind: 'written', backup: outcome.backup });
        return;
      case 'signed-out':
        setState({ kind: 'idle' });
        onSessionEnded();
        return;
      case 'failed':
      case 'unconfirmed':
        setState({ kind: outcome.kind });
        return;
    }
  };

  return (
    <section className="card set-section" aria-labelledby={`${id}-title`}>
      <header>
        <h2 id={`${id}-title`}>{t('settings.backups.title')}</h2>
        <p>{t('settings.backups.intro')}</p>
      </header>
      <div className="set-row">
        <div className="lbl">{t('settings.backups.location')}</div>
        <div className="ctl">
          <p className="set-value">
            {filled(t('settings.backups.location.value'), {
              name: <code>{t('settings.backups.name')}</code>,
              directory: <code>{t('settings.backups.directory')}</code>,
              variable: <code>{t('settings.backups.variable')}</code>,
            })}
          </p>
          <p className="hint">
            {filled(t('settings.backups.where'), {
              page: (
                <a href={guide} target="_blank" rel="noopener noreferrer">
                  {t('settings.backups.guide')}
                </a>
              ),
            })}
          </p>
        </div>
      </div>
      <div className="set-row" role="group" aria-labelledby={`${id}-on-demand`}>
        <div className="lbl" id={`${id}-on-demand`}>
          {t('settings.backups.onDemand')}
        </div>
        <div className="ctl">
          <button type="button" className="btn primary" aria-disabled={state.kind === 'writing'} aria-describedby={`${id}-when`} onClick={() => void backUp()}>
            {state.kind === 'writing' ? <span className="spin" aria-hidden="true" /> : null}
            {t('settings.backups.action')}
          </button>
          <div className="backup-result" role="status">
            {state.kind === 'writing' ? <p className="backup-writing">{t('settings.backups.writing')}</p> : null}
            {state.kind === 'written' ? (
              <p className="form-done">
                <Icon name="check" size="xs" />
                <span>
                  {filled(t('settings.backups.written'), {
                    file: <code className="backup-file">{state.backup.fileName}</code>,
                    time: <time dateTime={state.backup.createdAt}>{formatMoment(state.backup.createdAt)}</time>,
                  })}
                </span>
              </p>
            ) : null}
          </div>
          {state.kind === 'failed' || state.kind === 'unconfirmed' ? (
            <p className="form-error" role="alert">
              {t(state.kind === 'failed' ? 'settings.backups.failed' : 'settings.backups.unconfirmed')}
            </p>
          ) : null}
          <p className="hint" id={`${id}-when`}>
            {t('settings.backups.when')}
          </p>
        </div>
      </div>
    </section>
  );
}

// A catalogue text with its {placeholders} filled by elements.
function filled(text: string, parts: Record<string, ReactNode>): ReactNode[] {
  return text.split(/(\{\w+\})/).map((piece, index) => {
    const name = /^\{(\w+)\}$/.exec(piece)?.[1];
    return <Fragment key={index}>{name !== undefined && name in parts ? parts[name] : piece}</Fragment>;
  });
}
