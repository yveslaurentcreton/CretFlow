import { useState, type FormEvent } from 'react';
import { signIn, type SignInOutcome } from '../api/session';
import { Icon, Logo } from '../app/Icon';
import { t } from '../messages/messages';

const errors: Record<Exclude<SignInOutcome, 'signed-in'>, string> = {
  rejected: t('signIn.rejected'),
  failed: t('signIn.failed'),
};

export function SignIn({ onSignedIn }: { onSignedIn: () => void }) {
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string>();

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    setSubmitting(true);
    setError(undefined);
    const outcome = await signIn(String(form.get('userName')), String(form.get('password')));
    setSubmitting(false);
    if (outcome === 'signed-in') {
      onSignedIn();
      return;
    }

    setError(errors[outcome]);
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
