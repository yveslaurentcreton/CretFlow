import { useId } from 'react';
import type { Connection, Microsoft365Setup, RegistrationShape } from '../../api/connections';
import { Icon } from '../../app/Icon';
import { t } from '../../messages/messages';
import { AskIt, Breakable, CopyButton, FailedNotice, FieldError, GuideLink } from './parts';
import { isGuid } from './values';
import type { Errors, Field, Load, Mode, Values } from './wizardValues';

// The Microsoft 365 parts of the wizard (S-016): App details with the Entra ID panel, the form's own checks, and Done.

export function checkMicrosoft365(values: Values, mode: Mode): Errors {
  const found: Errors = {};
  if (mode === 'add' && values.label.trim() === '') {
    found.label = t('connections.wizard.label.required');
  }

  if (!isGuid(values.tenantId)) {
    found.tenantId = t('connections.wizard.tenant.invalid');
  }

  if (!isGuid(values.clientId)) {
    found.clientId = t('connections.wizard.client.invalid');
  }

  if (values.shape === null) {
    found.shape = t('connections.wizard.shape.required');
  }

  return found;
}

type DetailsProps = {
  formId: string;
  mode: Mode;
  values: Values;
  errors: Errors;
  formError: string | null;
  setup: Load<Microsoft365Setup>;
  originalShape: RegistrationShape | null;
  reason: string | null;
  onChange: (change: Partial<Values>) => void;
  onBlurId: (field: 'tenantId' | 'clientId') => void;
  onRetrySetup: () => void;
  busy: boolean;
};

export function Microsoft365Details({ formId, mode, values, errors, formError, setup, originalShape, reason, onChange, onBlurId, onRetrySetup, busy }: DetailsProps) {
  const id = (field: Field) => `${formId}-${field}`;
  const describedBy = (field: Field, hint: boolean) => [errors[field] === undefined ? null : `${id(field)}-error`, hint ? `${id(field)}-hint` : null].filter((part) => part !== null).join(' ') || undefined;
  const shapes = setup.kind === 'ok' ? setup.value.shapes : [];
  const chosen = shapes.find((shape) => shape.name === values.shape);
  const reauthorizing = mode !== 'add';
  const secretRequired = reauthorizing && values.shape === 'web' && (reason === 'keysMissing' || originalShape !== 'web');

  return (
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
            aria-describedby={describedBy('label', true)}
            autoComplete="off"
            maxLength={100}
          />
          <FieldError id={`${id('label')}-error`} message={errors.label} />
          <span className="hint" id={`${id('label')}-hint`}>
            {reauthorizing ? t('connections.wizard.label.reauthorizeHint') : t('connections.wizard.label.hint')}
          </span>
        </div>
        <div className="field">
          <label htmlFor={id('tenantId')}>{t('connections.wizard.tenant')}</label>
          <input
            id={id('tenantId')}
            className={errors.tenantId === undefined ? 'input mono' : 'input mono invalid'}
            value={values.tenantId}
            onChange={(event) => onChange({ tenantId: event.target.value })}
            onBlur={() => onBlurId('tenantId')}
            placeholder={t('connections.wizard.guidPlaceholder')}
            aria-invalid={errors.tenantId === undefined ? undefined : true}
            aria-describedby={describedBy('tenantId', true)}
            autoComplete="off"
            spellCheck={false}
          />
          <FieldError id={`${id('tenantId')}-error`} message={errors.tenantId} />
          <span className="hint" id={`${id('tenantId')}-hint`}>
            {t('connections.wizard.tenant.hint')}
          </span>
        </div>
        <div className="field">
          <label htmlFor={id('clientId')}>{t('connections.wizard.client')}</label>
          <input
            id={id('clientId')}
            className={errors.clientId === undefined ? 'input mono' : 'input mono invalid'}
            value={values.clientId}
            onChange={(event) => onChange({ clientId: event.target.value })}
            onBlur={() => onBlurId('clientId')}
            placeholder={t('connections.wizard.guidPlaceholder')}
            aria-invalid={errors.clientId === undefined ? undefined : true}
            aria-describedby={describedBy('clientId', true)}
            autoComplete="off"
            spellCheck={false}
          />
          <FieldError id={`${id('clientId')}-error`} message={errors.clientId} />
          <span className="hint" id={`${id('clientId')}-hint`}>
            {t('connections.wizard.client.hint')}
          </span>
        </div>
        <fieldset className="field radio-group" aria-describedby={errors.shape === undefined ? undefined : `${id('shape')}-error`}>
          <legend className="field-label">{t('connections.wizard.shape')}</legend>
          <div className="choice">
            {shapes.map((shape, index) => (
              <label key={shape.name} className={shape.allowed ? undefined : 'disabled'}>
                <input
                  type="radio"
                  name={`${formId}-shape`}
                  id={index === 0 ? id('shape') : undefined}
                  value={shape.name}
                  checked={values.shape === shape.name}
                  disabled={!shape.allowed}
                  onChange={() => onChange({ shape: shape.name })}
                />
                <b>{t(shape.name === 'web' ? 'connections.wizard.shape.web' : 'connections.wizard.shape.public')}</b>
                <small>
                  {shape.allowed
                    ? t(shape.name === 'web' ? 'connections.wizard.shape.web.hint' : shape.completion === 'automatic' ? 'connections.wizard.shape.public.automatic' : 'connections.wizard.shape.public.hint')
                    : t('connections.wizard.shape.notAllowed', { reason: shape.notAllowedReason ?? '' })}
                </small>
              </label>
            ))}
          </div>
          <FieldError id={`${id('shape')}-error`} message={errors.shape} />
        </fieldset>
        {values.shape === 'web' ? (
          <>
            <div className="grid-2 secret-fields">
              <div className="field">
                <label htmlFor={id('secret')}>{t('connections.wizard.secret')}</label>
                <input
                  id={id('secret')}
                  className={errors.secret === undefined ? 'input mono' : 'input mono invalid'}
                  type="password"
                  value={values.secret}
                  onChange={(event) => onChange({ secret: event.target.value })}
                  placeholder={reauthorizing && !secretRequired ? t('connections.wizard.secret.keepPlaceholder') : t('connections.wizard.secret.placeholder')}
                  aria-invalid={errors.secret === undefined ? undefined : true}
                  aria-describedby={describedBy('secret', false) === undefined ? `${formId}-secret-hint` : `${describedBy('secret', false)} ${formId}-secret-hint`}
                  autoComplete="new-password"
                  spellCheck={false}
                />
              </div>
              <div className="field">
                <label htmlFor={id('secretExpiresOn')}>{t('connections.wizard.expiresOn')}</label>
                <input
                  id={id('secretExpiresOn')}
                  className={errors.secretExpiresOn === undefined ? 'input' : 'input invalid'}
                  type="date"
                  value={values.secretExpiresOn}
                  onChange={(event) => onChange({ secretExpiresOn: event.target.value })}
                  aria-invalid={errors.secretExpiresOn === undefined ? undefined : true}
                  aria-describedby={describedBy('secretExpiresOn', false) === undefined ? `${formId}-secret-hint` : `${describedBy('secretExpiresOn', false)} ${formId}-secret-hint`}
                />
              </div>
            </div>
            <FieldError id={`${id('secret')}-error`} message={errors.secret} />
            <FieldError id={`${id('secretExpiresOn')}-error`} message={errors.secretExpiresOn} />
            <p className="hint secret-hint" id={`${formId}-secret-hint`}>
              {reauthorizing ? `${t(secretRequired ? 'connections.wizard.secret.required' : 'connections.wizard.secret.keep')} ` : ''}
              {t('connections.wizard.expiresOn.hint')}
            </p>
          </>
        ) : values.shape === 'public' ? (
          <p className="hint shape-note">{t(chosen?.completion === 'automatic' ? 'connections.wizard.noSecret.automatic' : 'connections.wizard.noSecret')}</p>
        ) : null}
        {formError === null ? null : (
          <p className="form-error" role="alert">
            {formError}
          </p>
        )}
      </div>
      <Microsoft365Panel setup={setup} shape={values.shape} onRetry={onRetrySetup} busy={busy} />
    </div>
  );
}

function Microsoft365Panel({ setup, shape, onRetry, busy }: { setup: Load<Microsoft365Setup>; shape: RegistrationShape | null; onRetry: () => void; busy: boolean }) {
  const redirectHint = useId();
  if (setup.kind !== 'ok') {
    return <PanelPending setup={setup} onRetry={onRetry} busy={busy} />;
  }

  const facts = setup.value.shapes.find((candidate) => candidate.name === shape) ?? setup.value.shapes.find((candidate) => candidate.allowed);
  const permissions = setup.value.permissions;
  return (
    <section className="register" aria-labelledby={`${redirectHint}-title`}>
      <h3 id={`${redirectHint}-title`}>
        <Icon name="ms" size="sm" />
        {t('connections.setup.title')}
      </h3>
      <div className="where">{t('connections.setup.where')}</div>
      {facts === undefined ? null : (
        <div className="field">
          <span className="field-label">{t('connections.setup.redirect', { platform: facts.platform })}</span>
          <div className="copy-field">
            <code>
              <Breakable text={facts.redirectUri} />
            </code>
            <CopyButton text={facts.redirectUri} label={t('connections.copy')} describedBy={`${redirectHint}-label`} />
            <span className="sr-only" id={`${redirectHint}-label`}>
              {t('connections.setup.redirectCopy')}
            </span>
          </div>
          <span className="hint">{t(facts.name === 'web' ? 'connections.setup.redirect.web' : 'connections.setup.redirect.public')}</span>
        </div>
      )}
      <div className="field">
        <span className="field-label">{t('connections.setup.permissions')}</span>
        <ul className="perms">
          {permissions.map((permission) => (
            <li key={permission.name}>
              <code>{permission.name}</code>
              <span className="badge accent plain">{t('connections.setup.required')}</span>
              <span>{permission.meaning}</span>
            </li>
          ))}
        </ul>
        <span className="hint">{t('connections.setup.permissions.hint')}</span>
      </div>
      <AskIt open={false} permissions={permissions.map((permission) => permission.name)} />
      <p className="hint guide-line">
        <Icon name="book" size="xs" />
        <span>
          {t('connections.setup.guide.before')}
          <GuideLink section="registration">{t('connections.setup.guide.link')}</GuideLink>
          {t('connections.setup.guide.after')}
        </span>
      </p>
    </section>
  );
}

// The panel while the setup facts load, or when they could not be read.
export function PanelPending({ setup, onRetry, busy }: { setup: { kind: 'loading' } | { kind: 'failed' }; onRetry: () => void; busy: boolean }) {
  if (setup.kind === 'loading') {
    return (
      <div className="register" role="status">
        <p className="hint">{t('connections.loading')}</p>
      </div>
    );
  }

  return (
    <div className="register">
      <FailedNotice onRetry={onRetry} busy={busy} />
    </div>
  );
}

export function Microsoft365Done({ connection, values }: { connection: Connection | null; values: Values }) {
  const label = connection?.label ?? values.label;
  const tenant = connection?.providerSettings.tenantId ?? values.tenantId;
  return (
    <div className="signin-box ok" role="status">
      <span className="big-icon ok">
        <Icon name="check" />
      </span>
      <h3>{t('connections.done.title', { label })}</h3>
      <p className="small">
        {connection?.accountName == null ? t('connections.done.noAccount') : t('connections.done.account', { account: connection.accountName })}{' '}
        <span className="mono">{tenant}</span>
        {t('connections.done.after')}
      </p>
    </div>
  );
}
