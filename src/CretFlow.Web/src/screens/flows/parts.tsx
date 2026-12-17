import { useEffect, useRef } from 'react';
import type { FlowState, FlowSummary, PauseReason, RunProgress } from '../../api/flows';
import { Icon } from '../../app/Icon';
import { formatMoment } from '../../messages/format';
import { t, type MessageKey } from '../../messages/messages';

export const pauseReasons: Record<PauseReason, MessageKey> = {
  removalsHeld: 'flows.pause.removalsHeld',
  googleQuota: 'flows.pause.googleQuota',
  sourceReauthorization: 'flows.pause.sourceReauthorization',
  targetReauthorization: 'flows.pause.targetReauthorization',
  targetCalendarMissing: 'flows.pause.targetCalendarMissing',
  definitionNotRunnable: 'flows.pause.definitionNotRunnable',
};

type BadgeTone = 'ok' | 'warn' | 'neutral' | 'accent' | 'danger';

type StateFacts = {
  state: FlowState;
  late: boolean;
  running: boolean;
  progress: RunProgress | null;
  lastRunAt: string | null;
  lastSuccessAt: string | null;
  // A flow being deleted: its events that remain on Google, and whether their removal is stuck.
  linkCount?: number;
  deletionStuck?: boolean;
};

// The state in words, so the badge does not rely on its colour: a run in progress before the stored state, since a
// running flow is active. An active flow is "Healthy" only once a check succeeded and it is not late.
export function stateBadge({ state, late, running, progress, lastRunAt, lastSuccessAt, linkCount, deletionStuck }: StateFacts): { text: string; tone: BadgeTone } {
  if (state === 'deleting') {
    if (linkCount === undefined) {
      return { text: t('flows.state.deleting'), tone: 'neutral' };
    }

    const one = linkCount === 1;
    // A removal that stopped with no event left stopped at the flow's stop marker, which goes last.
    return deletionStuck === true
      ? { text: linkCount === 0 ? t('flows.state.deletionStuck.marker') : one ? t('flows.state.deletionStuck.one') : t('flows.state.deletionStuck', { remaining: linkCount }), tone: 'warn' }
      : { text: one ? t('flows.state.deletingLeft.one') : t('flows.state.deletingLeft', { remaining: linkCount }), tone: 'neutral' };
  }

  if (running) {
    return {
      text: progress !== null && progress.total > 0 ? t('flows.state.running', { done: progress.applied, total: progress.total }) : t('flows.state.runningStarted'),
      tone: 'accent',
    };
  }

  switch (state) {
    case 'paused':
      return { text: t('flows.state.paused'), tone: 'warn' };
    case 'disabled':
      return { text: t('flows.state.disabled'), tone: 'neutral' };
    default:
      if (late) {
        return { text: t('flows.state.late'), tone: 'warn' };
      }

      if (lastSuccessAt === null) {
        return lastRunAt === null ? { text: t('flows.state.notChecked'), tone: 'neutral' } : { text: t('flows.state.noSuccess'), tone: 'warn' };
      }

      return { text: t('flows.state.healthy'), tone: 'ok' };
  }
}

// What the top bar counts: a flow that is paused or late, or whose checks never succeeded, or whose deletion is stuck,
// needs the owner.
export function needsAttention(flow: FlowSummary): boolean {
  return flow.state === 'paused' || (flow.state === 'active' && !flow.running && stateBadge(flow).tone === 'warn') || (flow.state === 'deleting' && flow.deletionStuck);
}

// The badge; withPause puts a paused flow's reason in it, as the list's cards show it.
export function StateBadge({ withPause = null, ...facts }: StateFacts & { withPause?: PauseReason | null }) {
  const badge = stateBadge(facts);
  const reason = withPause === null ? undefined : pauseReasons[withPause];
  if (facts.state === 'paused' && !facts.running && reason !== undefined) {
    badge.text = t(reason);
  }

  return (
    <span className={`badge ${badge.tone}`}>
      {facts.running ? <span className="spin" aria-hidden="true" /> : null}
      {badge.text}
    </span>
  );
}

export function momentOrNever(moment: string | null): string {
  return moment === null ? t('flows.never') : formatMoment(moment);
}

// Source to target: "Contoso" (Microsoft 365) to "Clients" (Google), with the providers' marks.
export function Route({ flow }: { flow: Pick<FlowSummary, 'sourceConnectionLabel' | 'targetConnectionLabel' | 'targetCalendarName'> }) {
  const source = flow.sourceConnectionLabel ?? t('flows.route.unknown');
  const target = flow.targetCalendarName ?? flow.targetConnectionLabel ?? t('flows.route.unknown');
  return (
    <span className="flow-route">
      <span className="prov" title={t('flows.provider.microsoft365')}>
        <Icon name="ms" />
      </span>
      <span className="flow-route-name">{source}</span>
      <span className="sr-only">{t('flows.route.to')}</span>
      <Icon name="arrow-right" size="xs" />
      <span className="prov" title={t('flows.provider.google')}>
        <Icon name="google" />
      </span>
      <span className="flow-route-name">{target}</span>
    </span>
  );
}

export function LoadingLine({ text }: { text: string }) {
  return (
    <p className="flow-loading" role="status">
      <span className="spin" aria-hidden="true" />
      {text}
    </p>
  );
}

// A request that got no usable answer, with the screen's own words and a way to try again.
export function FailedNotice({ text, onRetry, busy }: { text: string; onRetry: () => void; busy: boolean }) {
  return (
    <div className="banner danger notice-block" role="alert">
      <Icon name="alert" />
      <div className="grow">
        <b>{text}</b>
        <p>{t('flows.failed.body')}</p>
      </div>
      <button type="button" className="btn sm" onClick={onRetry} disabled={busy}>
        <Icon name="refresh" size="xs" />
        {t('flows.retry')}
      </button>
    </div>
  );
}

export const fastPoll = 5000;
export const slowPoll = 30000;

// Reads again every 5 seconds while a run is in progress, else every 30, and only while the page is visible; a page
// that becomes visible again reads at once. `loaded` changes with every answer, so the next read waits a full period.
// One read at a time: a page shown again while a read is under way sends no second one.
export function usePolling(poll: () => Promise<unknown>, running: boolean, loaded: unknown, active = true): void {
  const latest = useRef(poll);
  const reading = useRef(false);
  useEffect(() => {
    latest.current = poll;
  });

  useEffect(() => {
    if (!active) {
      return;
    }

    const read = () => {
      if (reading.current) {
        return;
      }

      reading.current = true;
      void latest.current().finally(() => {
        reading.current = false;
      });
    };
    const timer = window.setTimeout(
      () => {
        if (document.visibilityState !== 'hidden') {
          read();
        }
      },
      running ? fastPoll : slowPoll,
    );
    const onVisible = () => {
      if (document.visibilityState === 'visible') {
        read();
      }
    };
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [running, loaded, active]);
}
