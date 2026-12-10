import type { AuthorizationState, StartedAuthorization } from '../../api/connections';
import { Icon } from '../../app/Icon';
import { t, type MessageKey } from '../../messages/messages';
import { AskIt, CopyButton, FieldError, GuideLink, guideSectionName } from './parts';
import { guidePageOf, whatToAskSection, type Provider } from './values';
import type { Mode } from './wizardValues';

// The Sign in step for either provider (S-016, S-042): the link to the provider's page, waiting for the automatic
// completion or the paste-back field, and the refused sign-in with the server's explanation.

export type SignIn =
  | { kind: 'none' }
  | { kind: 'ready'; authorization: StartedAuthorization; waiting: boolean; startedAt: number }
  | { kind: 'failed'; outcome: AuthorizationState }
  | { kind: 'restart'; message: MessageKey };

export type Paste = { open: boolean; value: string; noLongerValid: boolean };

const texts: Record<Provider, { title: MessageKey; titleAgain: MessageKey; automatic: MessageKey; pasteBack: MessageKey; open: MessageKey; refused: MessageKey; said: MessageKey }> = {
  microsoft365: {
    title: 'connections.signIn.title',
    titleAgain: 'connections.signIn.titleAgain',
    automatic: 'connections.signIn.automatic',
    pasteBack: 'connections.signIn.pasteBack',
    open: 'connections.signIn.open',
    refused: 'connections.error.refused',
    said: 'connections.error.providerSaid',
  },
  google: {
    title: 'connections.google.signIn.title',
    titleAgain: 'connections.google.signIn.titleAgain',
    automatic: 'connections.google.signIn.automatic',
    pasteBack: 'connections.google.signIn.pasteBack',
    open: 'connections.google.signIn.open',
    refused: 'connections.google.error.refused',
    said: 'connections.google.error.providerSaid',
  },
};

type SignInStepProps = {
  formId: string;
  provider: Provider;
  mode: Mode;
  signIn: SignIn;
  paste: Paste;
  error: string | undefined;
  permissions: string[];
  busy: boolean;
  onSignInOpened: () => void;
  onPasteToggle: (open: boolean) => void;
  onPasteChange: (value: string) => void;
  onPaste: () => void;
  onRestart: () => void;
  onShowConnection: (id: string) => void;
};

export function SignInStep({ formId, provider, mode, signIn, paste, error, permissions, busy, onSignInOpened, onPasteToggle, onPasteChange, onPaste, onRestart, onShowConnection }: SignInStepProps) {
  if (signIn.kind === 'failed') {
    return <SignInError provider={provider} outcome={signIn.outcome} permissions={permissions} busy={busy} onRetry={onRestart} onShowConnection={onShowConnection} />;
  }

  if (signIn.kind === 'restart' || signIn.kind === 'none') {
    return (
      <div className="signin-box">
        <span className="big-icon">
          <Icon name="refresh" />
        </span>
        <h3>{t(signIn.kind === 'restart' ? signIn.message : 'connections.signIn.unfinished')}</h3>
        <button type="button" className="btn primary" onClick={onRestart} disabled={busy}>
          <Icon name="refresh" size="sm" />
          {t('connections.signIn.startAgain')}
        </button>
      </div>
    );
  }

  const { authorization, waiting } = signIn;
  const pasteBack = authorization.completion === 'pasteBack';
  const pasteId = `${formId}-address`;
  const text = texts[provider];
  return (
    <div className="signin-box">
      <span className="big-icon">
        <Icon name={provider === 'google' ? 'google' : 'ms'} />
      </span>
      <h3>{t(mode === 'add' ? text.title : text.titleAgain)}</h3>
      <p className="small muted signin-text">{t(pasteBack ? text.pasteBack : text.automatic)}</p>
      <a className="btn primary" href={authorization.authorizationUrl} target="_blank" rel="noopener noreferrer" onClick={onSignInOpened} onAuxClick={onSignInOpened}>
        {waiting && !pasteBack ? <span className="spin" aria-hidden="true" /> : <Icon name="external" size="sm" />}
        {t(waiting && !pasteBack ? 'connections.signIn.waiting' : text.open)}
      </a>
      {waiting && !pasteBack ? (
        <p className="sr-only" role="status">
          {t('connections.signIn.waiting')}
        </p>
      ) : null}
      <details className="more paste" open={paste.open} onToggle={(event) => onPasteToggle(event.currentTarget.open)}>
        <summary>{t(pasteBack ? 'connections.paste.summary' : 'connections.paste.notBack')}</summary>
        <form
          className="field paste-field"
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            onPaste();
          }}
        >
          <label htmlFor={pasteId}>{t('connections.paste.label')}</label>
          <div className="row">
            <input
              id={pasteId}
              className={error === undefined ? 'input mono' : 'input mono invalid'}
              value={paste.value}
              onChange={(event) => onPasteChange(event.target.value)}
              placeholder={t('connections.paste.placeholder', { redirectUri: authorization.redirectUri })}
              aria-invalid={error === undefined ? undefined : true}
              aria-describedby={error === undefined ? `${pasteId}-hint` : `${pasteId}-error ${pasteId}-hint`}
              autoComplete="off"
              spellCheck={false}
            />
            <button type="submit" className="btn" disabled={busy}>
              {busy ? <span className="spin" aria-hidden="true" /> : null}
              {t('connections.paste.complete')}
            </button>
          </div>
          <FieldError id={`${pasteId}-error`} message={error} />
          {paste.noLongerValid ? (
            <div>
              <button type="button" className="btn sm" onClick={onRestart} disabled={busy}>
                <Icon name="refresh" size="xs" />
                {t('connections.signIn.startAgain')}
              </button>
            </div>
          ) : null}
          <span className="hint" id={`${pasteId}-hint`}>
            {t('connections.paste.hint')}
          </span>
        </form>
      </details>
    </div>
  );
}

function SignInError({
  provider,
  outcome,
  permissions,
  busy,
  onRetry,
  onShowConnection,
}: {
  provider: Provider;
  outcome: AuthorizationState;
  permissions: string[];
  busy: boolean;
  onRetry: () => void;
  onShowConnection: (id: string) => void;
}) {
  const fromProvider = outcome.reason === 'providerError';
  // A permission unticked on Google's consent screen is named by the server; the advice is to leave every box ticked.
  // Microsoft's consent page has no boxes: its refusal keeps the server's action, below.
  const missing = provider === 'google' && outcome.reason === 'scopeMissing' ? outcome.detail : null;
  const code = outcome.providerCode ?? outcome.providerError;
  const known = outcome.explanation !== null;
  const section = fromProvider ? (outcome.guideSection ?? 'troubleshooting') : null;
  const page = guidePageOf(provider);
  const copyText = known
    ? t('connections.error.copy', { code: code ?? '', explanation: outcome.explanation ?? '', action: outcome.action ?? '', permissions: permissions.join(', ') })
    : t('connections.error.copyUnknown', { code: code ?? '', description: outcome.description ?? '', permissions: permissions.join(', ') });

  if (missing !== null) {
    return (
      <div className="signin-box err" role="alert">
        <span className="big-icon err">
          <Icon name="alert" />
        </span>
        <h3>{t('connections.error.notCompleted')}</h3>
        <p className="error-head">
          <span className="chip">{missing}</span>
          <b>{t('connections.error.permissionMissing')}</b>
        </p>
        {outcome.explanation === null ? null : <p className="small error-text">{outcome.explanation}</p>}
        <p className="small error-text">{t('connections.error.leaveTicked')}</p>
        <div className="row error-actions">
          <button type="button" className="btn primary" onClick={onRetry} disabled={busy}>
            <Icon name="refresh" size="sm" />
            {t('connections.error.tryAgain')}
          </button>
        </div>
      </div>
    );
  }

  return (
    <div className="signin-box err" role="alert">
      <span className="big-icon err">
        <Icon name="alert" />
      </span>
      <h3>{t(fromProvider ? texts[provider].refused : 'connections.error.notCompleted')}</h3>
      {code === null && !known ? null : (
        <p className="error-head">
          {code === null ? null : <span className="chip">{code}</span>}
          {known ? <b>{outcome.explanation}</b> : null}
        </p>
      )}
      {known ? (
        outcome.action === null ? null : <p className="small error-text">{outcome.action}</p>
      ) : (
        <p className="small error-text">{t(texts[provider].said, { description: outcome.description ?? code ?? '' })}</p>
      )}
      {section === null ? null : (
        <p className="small guide-line">
          <Icon name="book" size="xs" />
          <span>
            {t('connections.error.guide')}
            <GuideLink page={page} section={section}>
              {guideSectionName(section)}
            </GuideLink>
          </span>
        </p>
      )}
      <div className="row error-actions">
        <button type="button" className="btn primary" onClick={onRetry} disabled={busy}>
          <Icon name="refresh" size="sm" />
          {t('connections.error.tryAgain')}
        </button>
        {outcome.reason === 'duplicateAccount' && outcome.detail !== null ? (
          <button type="button" className="btn" onClick={() => onShowConnection(outcome.detail ?? '')}>
            {t('connections.error.showExisting')}
          </button>
        ) : null}
        {fromProvider ? <CopyButton text={copyText} label={t(provider === 'google' ? 'connections.error.copyDetails' : 'connections.error.copyForIt')} /> : null}
      </div>
      {fromProvider && known && provider === 'microsoft365' ? (
        <div className="ask-wrap">
          <AskIt open={outcome.guideSection === whatToAskSection} permissions={permissions} />
        </div>
      ) : null}
    </div>
  );
}
