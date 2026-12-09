import { useState, type FormEvent } from 'react';
import { signIn, type SignInOutcome } from '../api/session';
import { Icon, Logo } from '../app/Icon';
import { t } from '../messages/messages';

export function SignIn({ onSignedIn }: { onSignedIn: () => void }) {
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string>();

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setSubmitting(true);
    setError(undefined);
    const outcome = await signIn(String(form.get('userName')), String(form.get('password')), form.get('keepSignedIn') !== null);
    setSubmitting(false);
    if (outcome.kind === 'signed-in') {
      onSignedIn();
      return;
    }

    setError(errorFor(outcome));
  };

  return (
    <div className="auth">
      <div className="card auth-card">
        <div className="brand">
          <Logo />
          <b>{t('app.name')}</b>
        </div>
        <h1>{t('signIn.title')}</h1>
        <p>{t('signIn.intro')}</p>
        <form onSubmit={(event) => void submit(event)}>
          <div className="field">
            <label htmlFor="sign-in-user">{t('signIn.userName')}</label>
            <input className="input" id="sign-in-user" name="userName" autoComplete="username" required />
          </div>
          <div className="field">
            <label htmlFor="sign-in-password">{t('signIn.password')}</label>
            <input className="input" id="sign-in-password" name="password" type="password" autoComplete="current-password" required />
          </div>
          <label className="check auth-keep">
            <input type="checkbox" name="keepSignedIn" defaultChecked />
            <span className="small">{t('signIn.keepSignedIn')}</span>
          </label>
          {error === undefined ? null : (
            <p className="form-error" role="alert">
              {error}
            </p>
          )}
          <button type="submit" className="btn primary auth-submit" disabled={submitting}>
            {t(submitting ? 'signIn.submitting' : 'signIn.submit')}
          </button>
        </form>
        <div className="auth-foot">
          <Icon name="lock" size="xs" />
          <span>{t('signIn.foot')}</span>
        </div>
      </div>
    </div>
  );
}

function errorFor(outcome: Exclude<SignInOutcome, { kind: 'signed-in' }>): string {
  switch (outcome.kind) {
    case 'rejected':
      return t('signIn.rejected');
    case 'locked':
      return t('signIn.locked', { time: outcome.until.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) });
    case 'rate-limited':
      return t('signIn.rateLimited');
    case 'failed':
      return t('signIn.failed');
  }
}
