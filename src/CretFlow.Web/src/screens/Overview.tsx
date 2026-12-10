import { t, type MessageKey } from '../messages/messages';
import { AttentionList } from './AttentionList';
import { EmptyState } from './NothingYet';

type Stat = { label: MessageKey; value: string; detail: MessageKey };

// Until flows exist (a later milestone), the overview shows its empty state.
const stats: Stat[] = [
  { label: 'overview.stat.mirrored', value: '0', detail: 'overview.stat.mirrored.detail' },
  { label: 'overview.stat.unanswered', value: '0', detail: 'overview.stat.unanswered.detail' },
  { label: 'overview.stat.changes', value: '0', detail: 'overview.stat.changes.detail' },
  { label: 'overview.stat.nextCheck', value: '–', detail: 'overview.stat.nextCheck.detail' },
];

export function Overview() {
  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('overview.title')}</h1>
          <p>{t('overview.intro')}</p>
        </div>
      </div>
      <AttentionList />
      <div className="stats">
        {stats.map((stat) => (
          <div className="card stat" key={stat.label}>
            <div className="label">{t(stat.label)}</div>
            <div className="value">
              {stat.value}
              <small>{t(stat.detail)}</small>
            </div>
          </div>
        ))}
      </div>
      <div className="section-head">
        <h2>{t('overview.flows.title')}</h2>
        <span className="muted">{t('overview.flows.count')}</span>
      </div>
      <EmptyState title={t('overview.flows.emptyTitle')} body={t('overview.flows.emptyBody')} />
    </div>
  );
}
