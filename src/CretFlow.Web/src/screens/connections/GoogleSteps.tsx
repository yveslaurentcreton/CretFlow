import { useId } from 'react';
import type { GoogleSetup } from '../../api/connections';
import { Icon } from '../../app/Icon';
import { t, type MessageKey } from '../../messages/messages';
import { PanelPending } from './Microsoft365Steps';
import { Breakable, CopyButton, FieldError, GuideLink, Rich } from './parts';
import { googleGuide } from './values';
import type { Errors, Field, Load, Mode, Values } from './wizardValues';

// The Google parts of the wizard (S-042): App details with the consent-screen banner, the calendar access and the
// panel built from GET /api/connections/setup/google. The redirect URIs, whether the public one is allowed and why
// not, the application type and the scopes with their meanings all come from the server.

export function checkGoogle(values: Values, mode: Mode): Errors {
  const found: Errors = {};
  if (mode === 'add' && values.label.trim() === '') {
    found.label = t('connections.wizard.label.required');
  }

  if (values.clientId.trim() === '') {
    found.clientId = t('connections.google.client.required');
  }

  if (values.calendarAccess === null) {
    found.calendarAccess = t('connections.google.access.required');
  }

  if (values.redirectChoice === null) {
    found.redirectChoice = t('connections.google.redirect.required');
  }

  return found;
}

// The first redirect Google accepts for CretFlow's public URL: the public one when allowed, otherwise localhost.
export function firstAllowedRedirect(setup: GoogleSetup) {
  return setup.redirects.find((redirect) => redirect.allowed)?.name ?? null;
}

type DetailsProps = {
  formId: string;
  mode: Mode;
  values: Values;
  errors: Errors;
  formError: string | null;
  setup: Load<GoogleSetup>;
  onChange: (change: Partial<Values>) => void;
  onRetrySetup: () => void;
  busy: boolean;
};

export function GoogleDetails({ formId, mode, values, errors, formError, setup, onChange, onRetrySetup, busy }: DetailsProps) {
  const id = (field: Field) => `${formId}-${field}`;
  const errorOf = (field: Field) => (errors[field] === undefined ? undefined : `${id(field)}-error`);
  const reauthorizing = mode !== 'add';
  const strong = (key: MessageKey) => <b>{t(key)}</b>;

  return (
    <>
      <div className="banner warn consent-banner" role="note">
        <Icon name="alert" />
        <div className="grow">
          <b>{t('connections.google.consent.title')}</b>{' '}
          <Rich
            text={t('connections.google.consent.body')}
            parts={{ personal: strong('connections.google.consent.personal'), external: strong('connections.google.consent.external'), production: strong('connections.google.consent.production') }}
          />
        </div>
      </div>
      <div className="wiz-cols">
        <div>
          {reauthorizing ? <p className="hint step-intro">{t('connections.wizard.reauthorize.intro')}</p> : null}
          <div className="field">
            <label htmlFor={id('label')}>{t('connections.wizard.label')}</label>
            <input
              id={id('label')}
              className={errors.label === undefined ? 'input' : 'input invalid'}
              value={values.label}
              onChange={(event) => onChange({ label: event.target.value })}
              readOnly={reauthorizing}
              aria-invalid={errors.label === undefined ? undefined : true}
              aria-describedby={[errorOf('label'), reauthorizing ? `${id('label')}-hint` : undefined].filter((part) => part !== undefined).join(' ') || undefined}
              autoComplete="off"
              maxLength={100}
            />
            <FieldError id={`${id('label')}-error`} message={errors.label} />
            {reauthorizing ? (
              <span className="hint" id={`${id('label')}-hint`}>
                {t('connections.wizard.label.reauthorizeHint')}
              </span>
            ) : null}
          </div>
          <div className="field">
            <label htmlFor={id('clientId')}>{t('connections.google.client')}</label>
            <input
              id={id('clientId')}
              className={errors.clientId === undefined ? 'input mono' : 'input mono invalid'}
              value={values.clientId}
              onChange={(event) => onChange({ clientId: event.target.value })}
              placeholder={t('connections.google.client.placeholder')}
              aria-invalid={errors.clientId === undefined ? undefined : true}
              aria-describedby={errorOf('clientId')}
              autoComplete="off"
              spellCheck={false}
            />
            <FieldError id={`${id('clientId')}-error`} message={errors.clientId} />
          </div>
          <div className="field">
            <label htmlFor={id('secret')}>{t('connections.wizard.secret')}</label>
            <input
              id={id('secret')}
              className={errors.secret === undefined ? 'input mono' : 'input mono invalid'}
              type="password"
              value={values.secret}
              onChange={(event) => onChange({ secret: event.target.value })}
              placeholder={reauthorizing ? t('connections.wizard.secret.keepPlaceholder') : t('connections.wizard.secret.placeholder')}
              aria-invalid={errors.secret === undefined ? undefined : true}
              aria-describedby={[errorOf('secret'), reauthorizing ? `${id('secret')}-hint` : undefined].filter((part) => part !== undefined).join(' ') || undefined}
              autoComplete="new-password"
              spellCheck={false}
            />
            <FieldError id={`${id('secret')}-error`} message={errors.secret} />
            {reauthorizing ? (
              <span className="hint" id={`${id('secret')}-hint`}>
                {t('connections.google.secret.keep')}
              </span>
            ) : null}
          </div>
          <fieldset className="field radio-group" aria-describedby={[errorOf('calendarAccess'), reauthorizing ? `${id('calendarAccess')}-hint` : undefined].filter((part) => part !== undefined).join(' ') || undefined}>
            <legend className="field-label">{t('connections.google.access')}</legend>
            <div className="choice">
              {(['created', 'owned'] as const).map((access, index) => (
                <label key={access} className={reauthorizing && values.calendarAccess !== access ? 'disabled' : undefined}>
                  <input
                    type="radio"
                    name={`${formId}-calendarAccess`}
                    id={index === 0 ? id('calendarAccess') : undefined}
                    value={access}
                    checked={values.calendarAccess === access}
                    disabled={reauthorizing && values.calendarAccess !== access}
                    onChange={() => onChange({ calendarAccess: access })}
                  />
                  <b>{t(access === 'created' ? 'connections.google.access.created' : 'connections.google.access.owned')}</b>
                  {setup.kind === 'ok' ? (
                    <small>{t(access === 'created' ? 'connections.google.access.created.hint' : 'connections.google.access.owned.hint', { scopes: calendarScopesOf(setup, access) })}</small>
                  ) : null}
                </label>
              ))}
            </div>
            <FieldError id={`${id('calendarAccess')}-error`} message={errors.calendarAccess} />
            {reauthorizing ? (
              <span className="hint" id={`${id('calendarAccess')}-hint`}>
                {t('connections.google.access.reauthorizeHint')}
              </span>
            ) : null}
          </fieldset>
          {formError === null ? null : (
            <p className="form-error" role="alert">
              {formError}
            </p>
          )}
        </div>
        <GooglePanel formId={formId} values={values} errors={errors} setup={setup} onChange={onChange} onRetry={onRetrySetup} busy={busy} />
      </div>
    </>
  );
}

type PanelProps = {
  formId: string;
  values: Values;
  errors: Errors;
  setup: Load<GoogleSetup>;
  onChange: (change: Partial<Values>) => void;
  onRetry: () => void;
  busy: boolean;
};

function GooglePanel({ formId, values, errors, setup, onChange, onRetry, busy }: PanelProps) {
  const panel = useId();
  if (setup.kind !== 'ok') {
    return <PanelPending setup={setup} onRetry={onRetry} busy={busy} />;
  }

  const facts = setup.value;
  const redirect = facts.redirects.find((candidate) => candidate.name === values.redirectChoice) ?? facts.redirects.find((candidate) => candidate.allowed);
  const localhost = facts.redirects.find((candidate) => candidate.name === 'localhost');
  const permissions = facts.calendarAccesses.find((access) => access.name === values.calendarAccess)?.permissions ?? [];
  // The scopes every access needs (openid and email) are named beside the heading; the list shows those of the access.
  const isShared = (name: string) => facts.calendarAccesses.every((access) => access.permissions.some((permission) => permission.name === name));
  const own = permissions.filter((permission) => !isShared(permission.name));
  const shared = permissions.filter((permission) => isShared(permission.name));
  // Google refuses the public redirect (a LAN name or an IP address): there is nothing to choose, so the panel shows
  // the localhost redirect with the server's reason instead of the choice.
  const refused = facts.redirects.find((candidate) => candidate.name === 'public' && !candidate.allowed);
  const redirectError = errors.redirectChoice === undefined ? undefined : `${formId}-redirectChoice-error`;

  return (
    <section className="register" aria-labelledby={`${panel}-title`}>
      <h3 id={`${panel}-title`}>
        <Icon name="google" size="sm" />
        {t('connections.google.setup.title')}
      </h3>
      <div className="where">
        {t('connections.google.setup.where')}{' '}
        <Rich
          text={t('connections.google.setup.guide')}
          parts={{
            guide: (
              <GuideLink page="google-setup.md" section={googleGuide.project}>
                {t('connections.setup.guide.link')}
              </GuideLink>
            ),
          }}
        />
      </div>
      <div className="field">
        <span className="field-label">{t('connections.google.setup.clientType')}</span>
        <span className="small setup-value">{facts.clientType}</span>
      </div>
      {redirect === undefined ? null : (
        <div className="field">
          <span className="field-label">{t('connections.google.setup.redirect')}</span>
          <div className="copy-field">
            <code>
              <Breakable text={redirect.redirectUri} />
            </code>
            <CopyButton text={redirect.redirectUri} label={t('connections.copy')} describedBy={`${panel}-copy`} />
            <span className="sr-only" id={`${panel}-copy`}>
              {t('connections.setup.redirectCopy')}
            </span>
          </div>
          <span className="hint">
            {redirect.name === 'public'
              ? t('connections.google.setup.redirect.public')
              : t(redirect.completion === 'automatic' ? 'connections.google.setup.redirect.localAutomatic' : 'connections.google.setup.redirect.localPaste')}
          </span>
          {refused === undefined ? null : (
            <p className="hint redirect-refused">
              <Icon name="alert" size="xs" />
              <span>
                <b>{t('connections.google.redirect.refused')}</b> {refused.notAllowedReason ?? ''}{' '}
                <GuideLink page="google-setup.md" section={googleGuide.redirectUri}>
                  {t('connections.google.noHost.guide')}
                </GuideLink>
              </span>
            </p>
          )}
          {refused === undefined ? null : <FieldError id={`${formId}-redirectChoice-error`} message={errors.redirectChoice} />}
        </div>
      )}
      <div className="field">
        <div className="field-label scopes-label">
          <span id={`${panel}-scopes`}>{t('connections.google.setup.scopes')}</span>
          {shared.length === 0 ? null : (
            <span className="hint">{t('connections.google.setup.sharedScopes', { scopes: shared.map((permission) => permission.scope).join(t('connections.google.access.and')) })}</span>
          )}
        </div>
        <ul className="perms" aria-labelledby={`${panel}-scopes`}>
          {own.map((permission) => (
            <li key={permission.scope}>
              <code>
                <Breakable text={permission.scope} dots />
              </code>
              <span className="badge accent plain">{t('connections.setup.required')}</span>
              <span>{permission.meaning}</span>
            </li>
          ))}
        </ul>
      </div>
      {refused !== undefined ? null : (
        <details className="more no-host" open={values.redirectChoice === 'localhost' || errors.redirectChoice !== undefined}>
          <summary>{t('connections.google.noHost')}</summary>
          {localhost === undefined ? null : (
            <p className="hint">
              <Rich text={t('connections.google.noHost.body')} parts={{ uri: <span className="mono">{localhost.redirectUri}</span> }} />{' '}
              <GuideLink page="google-setup.md" section={googleGuide.redirectUri}>
                {t('connections.google.noHost.guide')}
              </GuideLink>
            </p>
          )}
          <fieldset className="field radio-group" aria-describedby={redirectError}>
            <legend className="field-label">{t('connections.google.redirect')}</legend>
            <div className="choice">
              {facts.redirects.map((choice, index) => (
                <label key={choice.name} className={choice.allowed ? undefined : 'disabled'}>
                  <input
                    type="radio"
                    name={`${formId}-redirectChoice`}
                    id={index === 0 ? `${formId}-redirectChoice` : undefined}
                    value={choice.name}
                    checked={values.redirectChoice === choice.name}
                    disabled={!choice.allowed}
                    onChange={() => onChange({ redirectChoice: choice.name })}
                  />
                  <b>{t(choice.name === 'public' ? 'connections.google.redirect.public' : 'connections.google.redirect.localhost')}</b>
                  <small>
                    {!choice.allowed
                      ? t('connections.wizard.shape.notAllowed', { reason: choice.notAllowedReason ?? '' })
                      : choice.name === 'public'
                        ? t('connections.google.redirect.public.hint', { host: hostOf(choice.redirectUri) })
                        : t(choice.completion === 'automatic' ? 'connections.google.redirect.localhost.automatic' : 'connections.google.redirect.localhost.paste')}
                  </small>
                </label>
              ))}
            </div>
            <FieldError id={`${formId}-redirectChoice-error`} message={errors.redirectChoice} />
          </fieldset>
        </details>
      )}
    </section>
  );
}

// The scopes that set a calendar access apart (those of the other access aside, without openid and email), as the
// server names them, for example "calendar.events.owned and calendar.calendarlist.readonly".
function calendarScopesOf(setup: Load<GoogleSetup>, access: 'created' | 'owned'): string {
  if (setup.kind !== 'ok') {
    return '';
  }

  const shared = (name: string) => setup.value.calendarAccesses.every((candidate) => candidate.permissions.some((permission) => permission.name === name));
  const own = setup.value.calendarAccesses.find((candidate) => candidate.name === access)?.permissions.filter((permission) => !shared(permission.name)) ?? [];
  return own.map((permission) => permission.name).join(t('connections.google.access.and'));
}

function hostOf(address: string): string {
  try {
    return new URL(address).host;
  } catch {
    return address;
  }
}
