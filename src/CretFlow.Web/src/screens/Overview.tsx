import { Icon } from '../app/Icon';
import { Link } from '../app/Link';
import { t, type MessageKey } from '../messages/messages';
import { AttentionList } from './attention/AttentionList';
import { InactiveNotice } from './connections/parts';
import { FlowCards, useFlowList } from './flows/FlowList';
import { FailedNotice, LoadingLine } from './flows/parts';
import { EmptyState } from './NothingYet';

type Stat = { label: MessageKey; value: string; detail: MessageKey };

// Without flows, the overview shows its empty figures; they are shown only when the list says there are no flows.
const stats: Stat[] = [
  { label: 'overview.stat.mirrored', value: '0', detail: 'overview.stat.mirrored.detail' },
  { label: 'overview.stat.unanswered', value: '0', detail: 'overview.stat.unanswered.detail' },
  { label: 'overview.stat.changes', value: '0', detail: 'overview.stat.changes.detail' },
  { label: 'overview.stat.nextCheck', value: '–', detail: 'overview.stat.nextCheck.detail' },
];

// The overview as a plain list until M-004: the attention items and the flows' cards, as the flows list shows them.
export function Overview({ onSessionEnded }: { onSessionEnded: () => void }) {
  const { list, busy, retry } = useFlowList(onSessionEnded);
  const flows = list.kind === 'loaded' ? list.flows : null;

  return (
    <div className="page">
      <div className="page-head">
        <div>
          <h1>{t('overview.title')}</h1>
          <p>{t('overview.intro')}</p>
        </div>
      </div>
      <AttentionList onSessionEnded={onSessionEnded} flows={flows} />
      {flows !== null && flows.length === 0 ? (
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
      ) : null}
      <div className="section-head">
        <h2>{t('overview.flows.title')}</h2>
        {flows === null ? null : (
          <span className="muted">
            {flows.length === 0 ? t('overview.flows.count') : flows.length === 1 ? t('overview.flows.countOne') : t('overview.flows.countMany', { count: flows.length })}
          </span>
        )}
        <span className="spacer" />
        {flows !== null && flows.length > 0 ? (
          <Link className="small" href="/flows">
            {t('overview.flows.all')}
          </Link>
        ) : null}
      </div>
      {list.kind === 'loading' ? (
        <LoadingLine text={t('flows.loading')} />
      ) : list.kind === 'inactive' ? (
        <InactiveNotice problem={list.problem} onRetry={retry} busy={busy} />
      ) : list.kind === 'failed' ? (
        <FailedNotice text={t('flows.failed.load')} onRetry={retry} busy={busy} />
      ) : list.flows.length === 0 ? (
        <EmptyState title={t('flows.empty.title')} body={t('flows.empty')}>
          <Link className="btn primary" href="/flows/new">
            <Icon name="plus" size="sm" />
            {t('flows.new')}
          </Link>
        </EmptyState>
      ) : (
        <FlowCards flows={list.flows} />
      )}
    </div>
  );
}
