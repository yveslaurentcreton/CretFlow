import { Logo } from '../app/Icon';
import { t } from '../messages/messages';

export function Unavailable({ onRetry }: { onRetry: () => void }) {
  return (
    <div className="auth">
      <div className="card auth-card">
        <div className="brand">
          <Logo />
          <b>{t('app.name')}</b>
        </div>
        <h1>{t('app.unavailable.title')}</h1>
        <p>{t('app.unavailable.body')}</p>
        <button type="button" className="btn primary auth-submit" onClick={onRetry}>
          {t('app.unavailable.retry')}
        </button>
      </div>
    </div>
  );
}
