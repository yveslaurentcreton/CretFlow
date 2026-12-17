import { useCallback, useEffect, useRef, useState } from 'react';
import type { Problem } from '../../api/connections';
import { flowsChangedEvent, listFlows, type FlowSummary } from '../../api/flows';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { formatMoment } from '../../messages/format';
import { t } from '../../messages/messages';
import { InactiveNotice } from '../connections/parts';
import { EmptyState } from '../EmptyState';
import { FailedNotice, LoadingLine, momentOrNever, Route, StateBadge, usePolling } from './parts';

export type ListState =
  | { kind: 'loading' }
  | { kind: 'loaded'; flows: FlowSummary[]; at: number }
  | { kind: 'inactive'; problem: Problem }
  | { kind: 'failed' };

// The flows of GET /api/flows, read again every 5 seconds while a run is in progress and every 30 seconds otherwise,
// while the page is visible. A read in the background that fails keeps the list; only the first read shows the failure.
export function useFlowList(onSessionEnded: () => void): { list: ListState; busy: boolean; retry: () => void } {
  const [list, setList] = useState<ListState>({ kind: 'loading' });
  const [busy, setBusy] = useState(false);
  const mounted = useRef(true);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const apply = useCallback(
    (answer: Awaited<ReturnType<typeof listFlows>>) => {
      if (!mounted.current) {
        return;
      }

      setBusy(false);
      switch (answer.kind) {
        case 'ok':
          setList({ kind: 'loaded', flows: answer.value, at: Date.now() });
          break;
        case 'inactive':
          setList({ kind: 'inactive', problem: answer.problem });
          break;
        case 'signed-out':
          onSessionEnded();
          break;
        default:
          setList((current) => (current.kind === 'loaded' ? { ...current, at: Date.now() } : { kind: 'failed' }));
      }
    },
    [onSessionEnded],
  );

  const load = useCallback(() => listFlows().then(apply), [apply]);

  useEffect(() => {
    void load();
    const reread = () => void load();
    window.addEventListener(flowsChangedEvent, reread);
    return () => window.removeEventListener(flowsChangedEvent, reread);
  }, [load]);

  const running = list.kind === 'loaded' && list.flows.some((flow) => flow.running);
  usePolling(load, running, list.kind === 'loaded' ? list.at : list.kind, list.kind === 'loaded');

  const retry = () => {
    setBusy(true);
    void load();
  };

  return { list, busy, retry };
}

// The flows list (S-049): one card per flow in the order of the concept's flow cards, each a link to its page.
export function FlowList({ onSessionEnded, focusHeading }: { onSessionEnded: () => void; focusHeading: boolean }) {
  const { list, busy, retry } = useFlowList(onSessionEnded);
  const heading = useRef<HTMLHeadingElement>(null);
  const focusAfterRender = useFocusAfterRender();

  useEffect(() => {
    if (focusHeading) {
      focusAfterRender(() => heading.current);
    }
    // Once, when the list opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const flows = list.kind === 'loaded' ? list.flows : [];

  const newFlow = (
    <Link className="btn primary" href="/flows/new">
      <Icon name="plus" size="sm" />
      {t('flows.new')}
    </Link>
  );

  return (
    <div className="page flows">
      <div className="page-head">
        <div>
          <h1 ref={heading} tabIndex={-1}>
            {t('flows.title')}
          </h1>
          <p>{t('flows.intro')}</p>
        </div>
        <span className="spacer" />
        {list.kind === 'loaded' && flows.length > 0 ? newFlow : null}
      </div>

      {list.kind === 'loading' ? (
        <LoadingLine text={t('flows.loading')} />
      ) : list.kind === 'inactive' ? (
        <InactiveNotice problem={list.problem} onRetry={retry} busy={busy} />
      ) : list.kind === 'failed' ? (
        <FailedNotice text={t('flows.failed.load')} onRetry={retry} busy={busy} />
      ) : flows.length === 0 ? (
        <EmptyState title={t('flows.empty.title')} body={t('flows.empty')}>
          {newFlow}
        </EmptyState>
      ) : (
        <FlowCards flows={flows} />
      )}
    </div>
  );
}

export function FlowCards({ flows }: { flows: FlowSummary[] }) {
  return (
    <ul className="flow-cards" aria-label={t('flows.list.label')}>
      {flows.map((flow) => (
        <li key={flow.id}>
          <FlowCard flow={flow} />
        </li>
      ))}
    </ul>
  );
}

// A paused flow's badge carries its reason; a late one says why beside the badge.
function FlowCard({ flow }: { flow: FlowSummary }) {
  const side = flow.state === 'active' && !flow.running && flow.late ? t('flows.card.late') : null;
  // The link is named by the flow and its state; the rest describes it.
  const id = `flow-${flow.id}`;
  return (
    <Link className="card flow-card" href={`/flows/${flow.id}`} data-flow-id={flow.id} aria-labelledby={`${id}-name ${id}-state`} aria-describedby={`${id}-more`}>
      <span className="flow-card-head" id={`${id}-state`}>
        <StateBadge {...flow} withPause={flow.pauseReason} />
        {side === null ? null : <span className="flow-card-side">{side}</span>}
      </span>
      <span className="flow-card-name" id={`${id}-name`}>
        {flow.name}
      </span>
      <span className="flow-card-more" id={`${id}-more`}>
        <Route flow={flow} />
        <span className="flow-metrics">
          <Metric label={t('flows.fact.lastCheck')} value={momentOrNever(flow.lastRunAt)} />
          <Metric label={t('flows.fact.lastChange')} value={momentOrNever(flow.lastChangeAt)} />
          <Metric label={t('flows.fact.mirrored')} value={String(flow.mirroredCount)} />
          <Metric label={t('flows.fact.unanswered')} value={String(flow.unansweredCount)} />
        </span>
      </span>
      <span className="flow-card-foot">
        <Icon name="clock" size="xs" />
        {flow.lastRebaselineAt === null ? t('flows.noRebaseline') : t('flows.lastRebaseline', { time: formatMoment(flow.lastRebaselineAt) })}
      </span>
    </Link>
  );
}

// A term and its value; spans, since the whole card is one link.
function Metric({ label, value }: { label: string; value: string }) {
  return (
    <span className="flow-metric">
      <span className="flow-metric-label">{label}</span>
      <span className="flow-metric-value">{value}</span>
    </span>
  );
}
