import { Link } from '../app/Link';
import { t } from '../messages/messages';
import { EmptyState } from './NothingYet';

export function NotFound() {
  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('screen.notFound.title')}</h1>
          <p>{t('screen.notFound.intro')}</p>
        </div>
      </div>
      <EmptyState title={t('screen.notFound.title')} body={t('screen.notFound.intro')}>
        <Link className="btn sm" href="/">
          {t('empty.backToOverview')}
        </Link>
      </EmptyState>
    </div>
  );
}
