import { useRef, useState, type FormEvent } from 'react';
import { createOwner, type CreateOwnerOutcome } from '../api/setup';
import { Icon, Logo } from '../app/Icon';
import { t } from '../messages/messages';
import { meetsPasswordRule, PasswordRule, passwordMinimumLength } from './PasswordRule';

// First start: the only screen until the owner exists. Afterwards the server closes it for good.
export function Setup({ onDone }: { onDone: () => void }) {
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string>();
  const [wrongCode, setWrongCode] = useState(false);
  const codeInput = useRef<HTMLInputElement>(null);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setError(undefined);
    setWrongCode(false);
    if (!meetsPasswordRule(password)) {
      setError(t('password.tooShort', { length: passwordMinimumLength }));
      return;
    }

    if (form.get('repeatPassword') !== password) {
      setError(t('password.notTheSame'));
      return;
    }

    setSubmitting(true);
    const outcome = await createOwner({
      setupCode: String(form.get('setupCode')),
      displayName: String(form.get('displayName')),
      userName: String(form.get('userName')),
      password,
    });
    setSubmitting(false);
    if (outcome.kind === 'created' || outcome.kind === 'closed') {
      onDone();
      return;
    }

    if (outcome.kind === 'wrong-code') {
      setWrongCode(true);
      codeInput.current?.focus();
      return;
    }

    setError(errorFor(outcome));
  };

  const [hintBefore, hintAfter] = t('setup.code.hint').split('{command}');

  return (
    <div className="auth">
      <div className="card auth-card">
        <div className="brand">
          <Logo />
          <b>{t('app.name')}</b>
        </div>
        <span className="badge accent plain auth-badge">{t('setup.badge')}</span>
        <h1>{t('setup.title')}</h1>
        <p>{t('setup.intro')}</p>
        <form onSubmit={(event) => void submit(event)}>
          <div className="field setup-code">
            <label htmlFor="setup-code">{t('setup.code')}</label>
            <input
              ref={codeInput}
              className={wrongCode ? 'input mono invalid' : 'input mono'}
              id="setup-code"
              name="setupCode"
              placeholder={t('setup.code.placeholder')}
              autoComplete="off"
              autoCapitalize="characters"
              spellCheck={false}
              aria-invalid={wrongCode ? true : undefined}
              aria-describedby={wrongCode ? 'setup-code-error setup-code-hint' : 'setup-code-hint'}
              onChange={() => setWrongCode(false)}
              required
            />
            {wrongCode ? (
              <div className="field-error" id="setup-code-error" role="alert">
                <Icon name="alert" size="xs" />
                <span>{t('setup.code.wrong')}</span>
              </div>
            ) : null}
            <p className="hint" id="setup-code-hint">
              {hintBefore}
              <code>{t('setup.code.command')}</code>
              {hintAfter}
            </p>
          </div>
          <div className="field">
            <label htmlFor="setup-name">{t('setup.displayName')}</label>
            <input className="input" id="setup-name" name="displayName" autoComplete="name" maxLength={100} required />
          </div>
          <div className="field">
            <label htmlFor="setup-user">{t('setup.userName')}</label>
            <input className="input" id="setup-user" name="userName" autoComplete="username" maxLength={256} required />
          </div>
          <div className="field">
            <label htmlFor="setup-password">{t('setup.password')}</label>
            <input
              className="input"
              id="setup-password"
              type="password"
              autoComplete="new-password"
              aria-describedby="setup-password-rule"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              required
            />
            <PasswordRule password={password} id="setup-password-rule" />
          </div>
          <div className="field">
            <label htmlFor="setup-repeat">{t('setup.repeatPassword')}</label>
            <input className="input" id="setup-repeat" name="repeatPassword" type="password" autoComplete="new-password" required />
          </div>
          {error === undefined ? null : (
            <p className="form-error" role="alert">
              {error}
            </p>
          )}
          <button type="submit" className="btn primary auth-submit" disabled={submitting}>
            {t(submitting ? 'setup.submitting' : 'setup.submit')}
          </button>
        </form>
        <div className="auth-foot">
          <Icon name="lock" size="xs" />
          <span>{t('setup.foot')}</span>
        </div>
      </div>
    </div>
  );
}

function errorFor(outcome: Extract<CreateOwnerOutcome, { kind: 'invalid' | 'rate-limited' | 'failed' }>): string {
  if (outcome.kind === 'failed') {
    return t('setup.failed');
  }

  if (outcome.kind === 'rate-limited') {
    return t('setup.rateLimited');
  }

  if (outcome.fields.includes('password')) {
    return t('password.tooShort', { length: passwordMinimumLength });
  }

  return outcome.fields.includes('userName') ? t('setup.userNameInvalid') : t('setup.failed');
}
