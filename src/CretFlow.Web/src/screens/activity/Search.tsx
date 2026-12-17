import type { SearchMatch } from '../../api/runs';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { t } from '../../messages/messages';
import { EmptyState } from '../EmptyState';
import { dayHeading, describeItem, formatClock } from './describe';
import { ActionIcon, eventTime } from './items';

// The matches of a search by title, one card per appointment (the newest title first), each with the entries that
// matched and the way to its whole history and to each entry's run.

type Group = { key: string; linkId: string | null; flowId: string; flowName: string; matches: SearchMatch[] };

function groupsOf(matches: SearchMatch[]): Group[] {
  const groups = new Map<string, Group>();
  for (const match of matches) {
    const key = match.item.linkId ?? `item-${match.item.id}`;
    const group = groups.get(key);
    if (group === undefined) {
      groups.set(key, { key, linkId: match.item.linkId, flowId: match.flowId, flowName: match.flowName, matches: [match] });
    } else {
      group.matches.push(match);
    }
  }

  return [...groups.values()];
}

type SearchResultsProps = {
  text: string;
  pending: boolean;
  matches: SearchMatch[];
  limited: boolean;
  filtered: boolean;
  timeZone: string;
  onHistory: (linkId: string, opener: HTMLElement) => void;
};

export function SearchResults({ text, pending, matches, limited, filtered, timeZone, onHistory }: SearchResultsProps) {
  const groups = groupsOf(matches);
  const summary =
    groups.length === 0 ? '' : t(groups.length === 1 ? 'activity.search.summary.one' : 'activity.search.summary', { appointments: groups.length, entries: matches.length });
  return (
    <section className="act-results" aria-labelledby="activity-results" aria-busy={pending}>
      <div className="section-head">
        <h2 id="activity-results">{t('activity.search.title')}</h2>
        <span className="muted">{t('activity.search.scope')}</span>
        <span className="spacer" />
        <span className="muted small" role="status">
          {pending ? t('activity.search.loading') : summary}
        </span>
      </div>
      {groups.length === 0 ? (
        <EmptyState title={t('activity.search.none', { text })} body={t(filtered ? 'activity.search.none.filtered' : 'activity.search.none.body')} />
      ) : (
        <ul className="act-groups">
          {groups.map((group) => (
            <MatchGroup key={group.key} group={group} timeZone={timeZone} onHistory={onHistory} />
          ))}
        </ul>
      )}
      {limited ? <p className="act-end">{t('activity.search.limited')}</p> : null}
    </section>
  );
}

function MatchGroup({ group, timeZone, onHistory }: { group: Group; timeZone: string; onHistory: (linkId: string, opener: HTMLElement) => void }) {
  const newest = group.matches[0].item;
  const when = group.matches.map((match) => eventTime(match.item, timeZone)).find((time) => time !== null) ?? null;
  const linkId = group.linkId;
  const titleId = `match-${group.key}`;
  return (
    <li className="card act-group">
      <div className="act-group-head">
        <span className="act-group-icon" aria-hidden="true">
          <Icon name="calendar" size="sm" />
        </span>
        <div className="grow">
          <h3 id={titleId}>{newest.title ?? t('activity.subject.unknown')}</h3>
          <p className="act-item-sub">{[when, group.flowName].filter((part): part is string => part !== null).join(' · ')}</p>
        </div>
        {linkId === null ? null : (
          <button type="button" className="btn sm" aria-describedby={titleId} onClick={(event) => onHistory(linkId, event.currentTarget)}>
            <Icon name="clock" size="xs" />
            {t('activity.history.open')}
          </button>
        )}
      </div>
      <ul className="act-items" aria-labelledby={titleId}>
        {group.matches.map((match) => (
          <li key={match.item.id} className={`act-item ${match.item.action}`}>
            <ActionIcon action={match.item.action} />
            <div className="act-item-body">
              <p className="act-sentence">{describeItem(match.item, timeZone)}</p>
              <p className="act-item-sub">
                <span>{t('activity.history.recorded', { day: dayHeading(match.item.recordedAt, timeZone), time: formatClock(match.item.recordedAt, timeZone) })}</span>
                <Link href={`/activity?run=${match.item.runId}`}>{t('activity.history.showRun')}</Link>
              </p>
            </div>
          </li>
        ))}
      </ul>
    </li>
  );
}
