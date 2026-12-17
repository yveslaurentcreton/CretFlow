import { Link } from '../app/Link';
import { t } from '../messages/messages';
import { EmptyState } from './EmptyState';

// The page heading names it; the card says it once more in words, with the way back.
export function NotFound() {
  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('screen.notFound.title')}</h1>
        </div>
      </div>
      <EmptyState body={t('screen.notFound.intro')}>
        <Link className="btn sm" href="/">
          {t('empty.backToOverview')}
        </Link>
      </EmptyState>
    </div>
  );
}
