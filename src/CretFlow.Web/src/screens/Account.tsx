import { useState, type FormEvent } from 'react';
import { changePassword, type Owner } from '../api/session';
import { Icon } from '../app/Icon';
import { t } from '../messages/messages';
import { meetsPasswordRule, PasswordRule, passwordMinimumLength } from './PasswordRule';

type Result = { kind: 'changed' } | { kind: 'error'; message: string };

export function Account({ owner, onSessionEnded }: { owner: Owner; onSessionEnded: () => void }) {
  const [newPassword, setNewPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [result, setResult] = useState<Result>();

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const formElement = event.currentTarget;
    const form = new FormData(formElement);
    setResult(undefined);
    if (!meetsPasswordRule(newPassword)) {
      setResult({ kind: 'error', message: t('password.tooShort', { length: passwordMinimumLength }) });
      return;
    }

    if (form.get('repeatPassword') !== newPassword) {
      setResult({ kind: 'error', message: t('password.notTheSame') });
      return;
    }

    setSubmitting(true);
    const outcome = await changePassword(String(form.get('currentPassword')), newPassword);
    setSubmitting(false);
    switch (outcome.kind) {
      case 'changed':
        formElement.reset();
        setNewPassword('');
        setResult({ kind: 'changed' });
        return;
      case 'signed-out':
        onSessionEnded();
        return;
      case 'wrong-current-password':
        setResult({ kind: 'error', message: t('account.password.wrongCurrent') });
        return;
      case 'locked':
        setResult({ kind: 'error', message: t('account.password.locked', { time: outcome.until.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) }) });
        return;
      case 'rate-limited':
        setResult({ kind: 'error', message: t('account.password.rateLimited') });
        return;
      case 'invalid':
        setResult({ kind: 'error', message: t('password.tooShort', { length: passwordMinimumLength }) });
        return;
      case 'failed':
        setResult({ kind: 'error', message: t('account.password.failed') });
        return;
    }
  };

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('account.title')}</h1>
          <p>{t('account.intro')}</p>
        </div>
      </div>
      <div className="account">
        <section className="card set-section">
          <header>
            <h2>{t('account.owner.title')}</h2>
          </header>
          <dl className="kv">
            <dt>{t('account.owner.name')}</dt>
            <dd>{owner.displayName}</dd>
            <dt>{t('account.owner.userName')}</dt>
            <dd>{owner.userName}</dd>
          </dl>
        </section>
        <section className="card set-section" aria-labelledby="change-password-title">
          <header>
            <h2 id="change-password-title">{t('account.password.title')}</h2>
            <p>{t('account.password.intro')}</p>
          </header>
          <form className="account-form" onSubmit={(event) => void submit(event)}>
            <div className="field">
              <label htmlFor="account-current">{t('account.password.current')}</label>
              <input className="input" id="account-current" name="currentPassword" type="password" autoComplete="current-password" required />
            </div>
            <div className="field">
              <label htmlFor="account-new">{t('account.password.new')}</label>
              <input
                className="input"
                id="account-new"
                type="password"
                autoComplete="new-password"
                aria-describedby="account-new-rule"
                value={newPassword}
                onChange={(event) => setNewPassword(event.target.value)}
                required
              />
              <PasswordRule password={newPassword} id="account-new-rule" />
            </div>
            <div className="field">
              <label htmlFor="account-repeat">{t('account.password.repeat')}</label>
              <input className="input" id="account-repeat" name="repeatPassword" type="password" autoComplete="new-password" required />
            </div>
            {result?.kind === 'error' ? (
              <p className="form-error" role="alert">
                {result.message}
              </p>
            ) : null}
            {result?.kind === 'changed' ? (
              <p className="form-done" role="status">
                <Icon name="check" size="xs" />
                {t('account.password.changed')}
              </p>
            ) : null}
            <button type="submit" className="btn primary account-submit" disabled={submitting}>
              <Icon name="key" size="sm" />
              {t(submitting ? 'account.password.submitting' : 'account.password.submit')}
            </button>
          </form>
        </section>
      </div>
    </div>
  );
}
