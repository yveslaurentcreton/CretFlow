import { createContext, useContext } from 'react';
import type { QuietEntry, Run, RunItem } from '../../api/runs';
import { Icon, type IconName } from '../../app/Icon';
import { Link } from '../../app/Link';
import { t } from '../../messages/messages';
import { countParts, formatClock, formatDuration, nodeText, outcomeOf, quietText, reasonText, runExplanation, type Tone } from './describe';
import { ItemList } from './items';

// One run of the list: when, which flow, why it ran, how it ended and what it changed; "Show items" opens its items
// under the row, in reading order after it.

// The flows that still exist, null while unknown: a flow's name links to its page only when the page exists.
export const ExistingFlows = createContext<ReadonlySet<string> | null>(null);

export function FlowName({ flowId, name, className }: { flowId: string; name: string; className: string }) {
  const existing = useContext(ExistingFlows);
  return existing === null || existing.has(flowId) ? (
    <Link className={className} href={`/flows/${flowId}`}>
      {name}
    </Link>
  ) : (
    <span className={className}>{name}</span>
  );
}

export type Details = { kind: 'loading' } | { kind: 'loaded'; items: RunItem[] } | { kind: 'failed' } | { kind: 'not-found' };

const statusIcons: Record<Tone, IconName> = {
  ok: 'check',
  danger: 'alert',
  warn: 'shield',
  neutral: 'x',
  accent: 'refresh',
};

export function StatusIcon({ run }: { run: Pick<Run, 'outcome'> }) {
  const outcome = outcomeOf(run.outcome);
  return (
    <span className={`act-status ${outcome.tone}`} aria-hidden="true">
      {run.outcome === 'running' ? (
        <span className="spin" />
      ) : (
        <Icon name={run.outcome === 'paused' || run.outcome === 'throttled' ? 'clock' : statusIcons[outcome.tone]} size="xs" />
      )}
    </span>
  );
}

const countTones: Record<string, string> = {
  created: 'accent',
  updated: 'accent',
  recreated: 'accent',
  removed: 'neutral',
  retired: 'neutral',
  skipped: 'neutral',
  failed: 'danger',
};

// A run in progress shows what it changed so far, and nothing while that is nothing.
export function Counts({ run }: { run: Pick<Run, 'counts' | 'outcome'> }) {
  const parts = countParts(run.counts);
  if (parts.length === 0) {
    return run.outcome === 'running' ? <span /> : <span className="act-nochange">{t('activity.counts.none')}</span>;
  }

  return (
    <span className="act-counts">
      {parts.map((part) => (
        <span key={part.key} className={`act-count ${countTones[part.key]}`}>
          {part.text}
        </span>
      ))}
    </span>
  );
}

type RunRowProps = {
  run: Run;
  timeZone: string;
  expanded: boolean;
  details: Details | undefined;
  // Items the list answered with the run (the failed items, under the outcome filter "failed").
  givenItems: RunItem[] | null;
  onToggle: () => void;
  onRetryDetails: () => void;
  onHistory: (linkId: string, opener: HTMLElement) => void;
  withFlow?: boolean;
};

export function RunRow({ run, timeZone, expanded, details, givenItems, onToggle, onRetryDetails, onHistory, withFlow = true }: RunRowProps) {
  const outcome = outcomeOf(run.outcome);
  const explanation = runExplanation(run);
  const duration = formatDuration(run.durationMilliseconds);
  const hasItems = (givenItems?.length ?? 0) > 0 || countParts(run.counts).length > 0;
  const itemsId = `run-${run.id}-items`;
  const labelId = `run-${run.id}-label`;
  return (
    <li className={`act-run${expanded ? ' open' : ''}`} data-run-id={run.id}>
      <div className="act-row">
        <StatusIcon run={run} />
        <div className="act-when">
          <span className="act-time" id={labelId}>
            {formatClock(run.startedAt, timeZone)}
          </span>
          {duration === null ? null : <span className="act-duration">{duration}</span>}
        </div>
        <div className="act-what">
          <div className="act-head">
            {withFlow ? <FlowName className="act-flow" flowId={run.flowId} name={run.flowName} /> : null}
            {run.outcome === 'succeeded' ? <span className="sr-only">{outcome.text}</span> : <span className={`badge ${outcome.tone}`}>{outcome.text}</span>}
          </div>
          <p className="act-sub">{reasonText(run)}</p>
          {explanation === null ? null : <p className={run.outcome === 'failed' ? 'act-explain danger' : 'act-explain'}>{explanation}</p>}
        </div>
        <Counts run={run} />
        <div className="act-toggle">
          {hasItems ? (
            <button type="button" className="btn ghost sm" aria-expanded={expanded} aria-controls={expanded ? itemsId : undefined} aria-describedby={labelId} onClick={onToggle}>
              <Icon name="chev-left" size="xs" />
              {t(expanded ? 'activity.items.hide' : 'activity.items.show')}
            </button>
          ) : null}
        </div>
      </div>
      {expanded ? (
        <div className="act-panel">
          <RunItems run={run} itemsId={itemsId} timeZone={timeZone} details={details} givenItems={givenItems} onRetry={onRetryDetails} onHistory={onHistory} />
          <RunFacts run={run} timeZone={timeZone} />
        </div>
      ) : null}
    </li>
  );
}

function RunItems({
  run,
  itemsId,
  timeZone,
  details,
  givenItems,
  onRetry,
  onHistory,
}: {
  run: Run;
  itemsId: string;
  timeZone: string;
  details: Details | undefined;
  givenItems: RunItem[] | null;
  onRetry: () => void;
  onHistory: (linkId: string, opener: HTMLElement) => void;
}) {
  const label = t('activity.items.label', { time: formatClock(run.startedAt, timeZone), flow: run.flowName });
  if (givenItems !== null && givenItems.length > 0) {
    return (
      <>
        <p className="act-panel-note">{t('activity.items.failedOnly')}</p>
        <ItemList items={givenItems} timeZone={timeZone} onHistory={onHistory} label={label} id={itemsId} />
      </>
    );
  }

  switch (details?.kind) {
    case 'loaded':
      return details.items.length === 0 ? (
        <p className="act-panel-note" id={itemsId}>
          {t('activity.items.none')}
        </p>
      ) : (
        <ItemList items={details.items} timeZone={timeZone} onHistory={onHistory} label={label} id={itemsId} />
      );
    case 'not-found':
      return (
        <p className="act-panel-note" id={itemsId} role="status">
          {t('activity.run.gone')}
        </p>
      );
    case 'failed':
      return (
        <div className="act-panel-error" id={itemsId} role="alert">
          <Icon name="alert" size="sm" />
          <span className="grow">{t('activity.items.failed')}</span>
          <button type="button" className="btn sm" onClick={onRetry}>
            <Icon name="refresh" size="xs" />
            {t('activity.retry')}
          </button>
        </div>
      );
    default:
      return (
        <p className="flow-loading" id={itemsId} role="status">
          <span className="spin" aria-hidden="true" />
          {t('activity.items.loading')}
        </p>
      );
  }
}

// The run's facts under its items: when exactly, how long, which version of the flow, what it read, and each step.
function RunFacts({ run, timeZone }: { run: Run; timeZone: string }) {
  const duration = formatDuration(run.durationMilliseconds);
  const stopped = run.nodes.find((node) => node.outcome !== null && node.outcome !== 'succeeded');
  return (
    <p className="act-facts">
      <span>{t('activity.facts.started', { time: new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'medium', timeZone }).format(new Date(run.startedAt)) })}</span>
      {duration === null ? null : <span>{t('activity.facts.duration', { duration })}</span>}
      <span>{t('activity.facts.read', { count: run.counts.read })}</span>
      <span>{t('activity.facts.version', { version: run.flowVersion })}</span>
      {stopped === undefined ? null : <span>{t('activity.facts.stoppedAt', { step: nodeText(stopped.nodeId) })}</span>}
    </p>
  );
}

export function QuietRow({ entry, timeZone, withFlow = true }: { entry: QuietEntry; timeZone: string; withFlow?: boolean }) {
  return (
    <li className="act-run act-quiet">
      <div className="act-row">
        <span className="act-status quiet" aria-hidden="true">
          <Icon name="check" size="xs" />
        </span>
        <div className="act-when">
          <span className="act-time">{formatClock(entry.lastRunAt, timeZone)}</span>
        </div>
        <div className="act-what">
          <p className="act-sub">
            {withFlow ? <FlowName className="act-flow quiet" flowId={entry.flowId} name={entry.flowName} /> : null}
            <span className="act-quiet-text">{quietText(entry, timeZone)}</span>
          </p>
        </div>
      </div>
    </li>
  );
}
