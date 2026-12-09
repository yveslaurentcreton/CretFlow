import type { ReactNode } from 'react';
import { Icon } from '../app/Icon';
import { Link } from '../app/Link';
import { t } from '../messages/messages';

export function NothingYet({ title, intro }: { title: string; intro: string }) {
  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{title}</h1>
          <p>{intro}</p>
        </div>
      </div>
      <EmptyState title={t('empty.title')} body={t('empty.body')}>
        <Link className="btn sm" href="/">
          {t('empty.backToOverview')}
        </Link>
      </EmptyState>
    </div>
  );
}

export function EmptyState({ title, body, children }: { title: string; body: string; children?: ReactNode }) {
  return (
    <section className="empty">
      <span className="empty-icon">
        <Icon name="info" />
      </span>
      <h2>{title}</h2>
      <p>{body}</p>
      {children}
    </section>
  );
}
