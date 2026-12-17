import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore, type ReactNode } from 'react';
import { listFlows } from '../../api/flows';
import { getRun, listRuns, searchMaximumLength, searchMaximumResults, searchRuns, type HistoryEntry, type RunEntry, type RunWithItems, type SearchMatch } from '../../api/runs';
import { Icon } from '../../app/Icon';
import { Link } from '../../app/Link';
import { navigate, replace, subscribe } from '../../app/router';
import { useFocusAfterRender } from '../../app/useFocusAfterRender';
import { t } from '../../messages/messages';
import { EmptyState } from '../EmptyState';
import { usePolling } from '../flows/parts';
import { appendPage, browserTimeZone, dayHeading, entryDayKey, entryMoment, foldQuiet } from './describe';
import { HistoryPanel } from './History';
import { ExistingFlows, QuietRow, RunRow, type Details } from './RunRow';
import { SearchResults } from './Search';

// The activity screen (S-052): every run, newest first, by day; a run's items with readable sentences; the failed runs;
// the search by title; and one appointment's history. The flow, the outcome filter, a single run and an open history
// are kept in the address (ids and a word only); the search text, which may hold a title, is not.

export const pageSize = 50;

type Query = { flowId: string | null; failed: boolean; runId: string | null; linkId: string | null };

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function idParameter(parameters: URLSearchParams, name: string): string | null {
  const value = parameters.get(name);
  return value !== null && guid.test(value) ? value.toLowerCase() : null;
}

function queryOf(search: string): Query {
  const parameters = new URLSearchParams(search);
  return {
    flowId: idParameter(parameters, 'flow'),
    failed: parameters.get('outcome') === 'failed',
    runId: idParameter(parameters, 'run'),
    linkId: idParameter(parameters, 'link'),
  };
}

function addressOf(query: Query): string {
  const parameters = new URLSearchParams();
  if (query.runId !== null) {
    parameters.set('run', query.runId);
  } else {
    if (query.flowId !== null) {
      parameters.set('flow', query.flowId);
    }

    if (query.failed) {
      parameters.set('outcome', 'failed');
    }
  }

  if (query.linkId !== null) {
    parameters.set('link', query.linkId);
  }

  const text = parameters.toString();
  return text === '' ? '/activity' : `/activity?${text}`;
}

function useSearchString(): string {
  return useSyncExternalStore(subscribe, () => window.location.search);
}

type ListState = { kind: 'loading' } | { kind: 'loaded'; entries: HistoryEntry[]; next: string | null; pages: number; at: number } | { kind: 'failed' };

export function Activity({ onSessionEnded, timeZone = browserTimeZone() }: { onSessionEnded: () => void; timeZone?: string }) {
  const query = queryOf(useSearchString());
  const [text, setText] = useState('');
  const [opener, setOpener] = useState<HTMLElement | null>(null);
  const flowNames = useFlowNames();
  const heading = useRef<HTMLHeadingElement>(null);
  const focusAfterRender = useFocusAfterRender();
  const searching = text.trim() !== '';

  const go = (next: Partial<Query>, push = false) => {
    const address = addressOf({ ...query, ...next });
    if (push) {
      navigate(address);
    } else {
      replace(address);
    }
  };

  const openHistory = (linkId: string, from: HTMLElement) => {
    setOpener(from);
    go({ linkId });
  };

  // A single run opened from a history starts at the top, with the focus on its heading.
  const runId = query.runId;
  useEffect(() => {
    document.querySelector('.content')?.scrollTo?.({ top: 0 });
    if (runId !== null) {
      focusAfterRender(() => heading.current);
    }
  }, [runId, focusAfterRender]);

  const names = new Map(flowNames);
  return (
    <ExistingFlows.Provider value={flowNames.existing}>
      <div className="page activity">
        <div className="page-head">
          <div>
            <h1 ref={heading} tabIndex={-1}>
              {t('activity.title')}
            </h1>
            <p>{t('activity.intro')}</p>
          </div>
        </div>

        {query.runId !== null ? (
          <SingleRun key={query.runId} runId={query.runId} timeZone={timeZone} onSessionEnded={onSessionEnded} onHistory={openHistory} />
        ) : (
          <>
            <Toolbar query={query} flowNames={names} text={text} onText={setText} onFlow={(flowId) => go({ flowId })} onFailed={(failed) => go({ failed })} />
            {searching ? (
              <Search text={text.trim()} query={query} timeZone={timeZone} onSessionEnded={onSessionEnded} onHistory={openHistory} />
            ) : (
              <RunList
                key={`${query.flowId ?? 'all'}|${query.failed}`}
                query={query}
                timeZone={timeZone}
                onSessionEnded={onSessionEnded}
                onHistory={openHistory}
                onFlowNames={flowNames.learn}
                onClearFilters={() => go({ flowId: null, failed: false })}
              />
            )}
          </>
        )}

        {query.linkId !== null ? (
          <HistoryPanel
            key={query.linkId}
            linkId={query.linkId}
            flowNames={names}
            timeZone={timeZone}
            opener={opener}
            onClose={() => {
              setOpener(null);
              go({ linkId: null });
            }}
            onSessionEnded={onSessionEnded}
          />
        ) : null}
      </div>
    </ExistingFlows.Provider>
  );
}

// The names of the flows, from the flows list and from the runs seen, so a run of a deleted flow keeps its name.
// Existing is the set of flows that still exist, null until the flows list answered: a deleted flow's runs name it
// without a link.
type FlowNames = ReadonlyMap<string, string> & { learn: (entries: { flowId: string; flowName: string }[]) => void; existing: ReadonlySet<string> | null };

function useFlowNames(): FlowNames {
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  const [existing, setExisting] = useState<ReadonlySet<string> | null>(null);
  useEffect(() => {
    let current = true;
    void listFlows().then((answer) => {
      if (current && answer.kind === 'ok') {
        setNames((known) => new Map([...known, ...answer.value.map((flow) => [flow.id, flow.name] as const)]));
        setExisting(new Set(answer.value.map((flow) => flow.id)));
      }
    });
    return () => {
      current = false;
    };
  }, []);

  const learn = useCallback((entries: { flowId: string; flowName: string }[]) => {
    setNames((known) => {
      const unknown = entries.filter((entry) => !known.has(entry.flowId));
      return unknown.length === 0 ? known : new Map([...known, ...unknown.map((entry) => [entry.flowId, entry.flowName] as const)]);
    });
  }, []);

  return useMemo(() => Object.assign(new Map(names), { learn, existing }), [names, learn, existing]);
}

type ToolbarProps = {
  query: Query;
  flowNames: ReadonlyMap<string, string>;
  text: string;
  onText: (text: string) => void;
  onFlow: (flowId: string | null) => void;
  onFailed: (failed: boolean) => void;
};

function Toolbar({ query, flowNames, text, onText, onFlow, onFailed }: ToolbarProps) {
  const options = [...flowNames].sort(([, a], [, b]) => a.localeCompare(b));
  if (query.flowId !== null && !flowNames.has(query.flowId)) {
    options.push([query.flowId, t('activity.filter.flowUnknown')]);
  }

  return (
    <div className="act-toolbar">
      <form className="act-search" role="search" onSubmit={(event) => event.preventDefault()}>
        <Icon name="search" size="sm" />
        <input
          className="input"
          type="search"
          value={text}
          maxLength={searchMaximumLength}
          placeholder={t('activity.search.placeholder')}
          aria-label={t('activity.search.label')}
          autoComplete="off"
          spellCheck={false}
          onChange={(event) => onText(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Escape' && text !== '') {
              event.preventDefault();
              onText('');
            }
          }}
        />
      </form>
      <label className="act-filter">
        <span>{t('activity.filter.flow')}</span>
        <select className="select" value={query.flowId ?? ''} onChange={(event) => onFlow(event.target.value === '' ? null : event.target.value)}>
          <option value="">{t('activity.filter.allFlows')}</option>
          {options.map(([id, name]) => (
            <option key={id} value={id}>
              {name}
            </option>
          ))}
        </select>
      </label>
      <label className="act-filter">
        <span>{t('activity.filter.outcome')}</span>
        <select className="select" value={query.failed ? 'failed' : ''} onChange={(event) => onFailed(event.target.value === 'failed')}>
          <option value="">{t('activity.filter.allRuns')}</option>
          <option value="failed">{t('activity.filter.failed')}</option>
        </select>
      </label>
    </div>
  );
}

type ListProps = {
  query: Query;
  timeZone: string;
  onSessionEnded: () => void;
  onHistory: (linkId: string, opener: HTMLElement) => void;
  onFlowNames: (entries: { flowId: string; flowName: string }[]) => void;
  onClearFilters: () => void;
};

// The list, a page at a time ("Older runs"). While only the first page is shown it is read again, every 5 seconds
// while a run is under way and every 30 seconds otherwise; once older pages are shown it stays as it is.
function RunList({ query, timeZone, onSessionEnded, onHistory, onFlowNames, onClearFilters }: ListProps) {
  const [list, setList] = useState<ListState>({ kind: 'loading' });
  const [more, setMore] = useState<'idle' | 'loading' | 'failed'>('idle');
  const [announcement, setAnnouncement] = useState('');
  const [busy, setBusy] = useState(false);
  const [expanded, setExpanded] = useState<ReadonlySet<string>>(new Set());
  const [details, setDetails] = useState<ReadonlyMap<string, Details>>(new Map());
  const mounted = useRef(true);
  const loadingOlder = useRef(false);
  const filter = useMemo(() => ({ flowId: query.flowId, outcome: query.failed ? ('failed' as const) : null, limit: pageSize }), [query.flowId, query.failed]);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const loadDetails = useCallback(
    async (id: string) => {
      setDetails((known) => new Map(known).set(id, { kind: 'loading' }));
      const answer = await getRun(id);
      if (!mounted.current) {
        return;
      }

      if (answer.kind === 'signed-out') {
        onSessionEnded();
        return;
      }

      const next: Details = answer.kind === 'ok' ? { kind: 'loaded', items: answer.value.items } : answer.kind === 'not-found' ? { kind: 'not-found' } : { kind: 'failed' };
      setDetails((known) => new Map(known).set(id, next));
    },
    [onSessionEnded],
  );

  const listRef = useRef(list);
  const expandedRef = useRef(expanded);
  useEffect(() => {
    listRef.current = list;
    expandedRef.current = expanded;
  });

  // The first page; a read in the background (poll) is dropped once older pages are shown, and a failed one keeps the
  // list as it is.
  const loadFirst = useCallback(
    async (poll = true) => {
      const answer = await listRuns(filter);
      if (!mounted.current) {
        return;
      }

      setBusy(false);
      const current = listRef.current;
      // Older pages continue the list that is shown: a read in the background does not replace it under them.
      if (poll && ((current.kind === 'loaded' && current.pages > 1) || loadingOlder.current)) {
        return;
      }

      switch (answer.kind) {
        case 'ok': {
          const entries = appendPage([], answer.value);
          onFlowNames(entries);
          // A run that was running and is shown open gets its items read again.
          if (current.kind === 'loaded') {
            for (const entry of current.entries) {
              if (entry.kind === 'run' && entry.outcome === 'running' && expandedRef.current.has(entry.id)) {
                void loadDetails(entry.id);
              }
            }
          }

          setList({ kind: 'loaded', entries, next: answer.value.next, pages: 1, at: Date.now() });
          break;
        }
        case 'signed-out':
          onSessionEnded();
          break;
        default:
          setList(current.kind === 'loaded' ? { ...current, at: Date.now() } : { kind: 'failed' });
      }
    },
    [filter, onFlowNames, onSessionEnded, loadDetails],
  );

  useEffect(() => {
    void loadFirst(false);
  }, [loadFirst]);

  const loaded = list.kind === 'loaded' ? list : null;
  const running = loaded?.entries.some((entry) => entry.kind === 'run' && entry.outcome === 'running') ?? false;
  usePolling(loadFirst, running, loaded?.at ?? list.kind, loaded !== null && loaded.pages === 1);

  const loadOlder = async () => {
    if (loaded === null || loaded.next === null) {
      return;
    }

    setMore('loading');
    loadingOlder.current = true;
    const answer = await listRuns({ ...filter, before: loaded.next }).finally(() => {
      loadingOlder.current = false;
    });
    if (!mounted.current) {
      return;
    }

    if (answer.kind === 'signed-out') {
      onSessionEnded();
      return;
    }

    if (answer.kind !== 'ok') {
      setMore('failed');
      return;
    }

    setMore('idle');
    onFlowNames(answer.value.entries);
    const current = listRef.current;
    if (current.kind !== 'loaded') {
      return;
    }

    const entries = appendPage(current.entries, answer.value);
    const added = entries.length - current.entries.length;
    setAnnouncement(added === 0 ? t('activity.older.noneNew') : t('activity.older.loaded', { count: added }));
    setList({ ...current, entries, next: answer.value.next, pages: current.pages + 1 });
  };

  const toggle = (entry: RunEntry) => {
    const open = !expanded.has(entry.id);
    setExpanded((known) => {
      const next = new Set(known);
      if (open) {
        next.add(entry.id);
      } else {
        next.delete(entry.id);
      }

      return next;
    });
    const given = entry.items !== null && entry.items.length > 0;
    const known = details.get(entry.id);
    if (open && !given && (known === undefined || known.kind === 'failed')) {
      void loadDetails(entry.id);
    }
  };

  if (list.kind === 'loading') {
    return (
      <p className="flow-loading" role="status">
        <span className="spin" aria-hidden="true" />
        {t('activity.loading')}
      </p>
    );
  }

  if (list.kind === 'failed') {
    return (
      <LoadFailed
        busy={busy}
        onRetry={() => {
          setBusy(true);
          void loadFirst(false);
        }}
      />
    );
  }

  if (list.entries.length === 0) {
    const filtered = query.flowId !== null || query.failed;
    return filtered ? (
      <EmptyState
        title={t(query.failed ? 'activity.empty.failed' : 'activity.empty.filtered')}
        body={t(query.failed ? 'activity.empty.failed.body' : 'activity.empty.filtered.body')}
      >
        <button type="button" className="btn sm" onClick={onClearFilters}>
          {t('activity.filter.clear')}
        </button>
      </EmptyState>
    ) : (
      <EmptyState title={t('activity.empty')} body={t('activity.empty.body')}>
        <Link className="btn sm" href="/flows">
          {t('activity.empty.toFlows')}
        </Link>
      </EmptyState>
    );
  }

  return (
    <>
      <p className="act-summary">{t(query.failed ? 'activity.summary.failed' : 'activity.summary')}</p>
      <Days
        entries={foldQuiet(list.entries, timeZone)}
        timeZone={timeZone}
        render={(entry) =>
          entry.kind === 'quiet' ? (
            <QuietRow key={`quiet-${entry.flowId}-${entry.hourStart}`} entry={entry} timeZone={timeZone} withFlow={query.flowId === null} />
          ) : (
            <RunRow
              key={entry.id}
              run={entry}
              timeZone={timeZone}
              expanded={expanded.has(entry.id)}
              details={details.get(entry.id)}
              givenItems={entry.items}
              onToggle={() => toggle(entry)}
              onRetryDetails={() => void loadDetails(entry.id)}
              onHistory={onHistory}
              withFlow={query.flowId === null}
            />
          )
        }
      />
      <div className="act-older">
        {list.next === null ? (
          <p className="act-end">{t('activity.older.end')}</p>
        ) : (
          <button type="button" className="btn" onClick={() => void loadOlder()} disabled={more === 'loading'}>
            {more === 'loading' ? <span className="spin" aria-hidden="true" /> : null}
            {t(more === 'loading' ? 'activity.older.loading' : 'activity.older')}
          </button>
        )}
        {more === 'failed' ? (
          <p className="field-error" role="alert">
            <Icon name="alert" size="xs" />
            {t('activity.older.failed')}
          </p>
        ) : null}
        <p className="sr-only" role="status">
          {announcement}
        </p>
      </div>
    </>
  );
}

// Entries grouped by the day they ran, in the browser's time zone, each day a list under its heading.
function Days({ entries, timeZone, render }: { entries: HistoryEntry[]; timeZone: string; render: (entry: HistoryEntry) => ReactNode }) {
  const days: { key: string; at: string; entries: HistoryEntry[] }[] = [];
  for (const entry of entries) {
    const key = entryDayKey(entry, timeZone);
    const last = days[days.length - 1];
    if (last !== undefined && last.key === key) {
      last.entries.push(entry);
    } else {
      days.push({ key, at: entryMoment(entry), entries: [entry] });
    }
  }

  return (
    <div className="act-days">
      {days.map((group) => {
        const id = `day-${group.key}`;
        return (
          <section key={group.key} className="act-day" aria-labelledby={id}>
            <h2 className="act-day-title" id={id}>
              {dayHeading(group.at, timeZone)}
            </h2>
            <ul className="card act-runs">{group.entries.map(render)}</ul>
          </section>
        );
      })}
    </div>
  );
}

function LoadFailed({ busy, onRetry, text = t('activity.failed') }: { busy: boolean; onRetry: () => void; text?: string }) {
  return (
    <div className="banner danger notice-block" role="alert">
      <Icon name="alert" />
      <div className="grow">
        <b>{text}</b>
        <p>{t('activity.failed.body')}</p>
      </div>
      <button type="button" className="btn sm" onClick={onRetry} disabled={busy}>
        <Icon name="refresh" size="xs" />
        {t('activity.retry')}
      </button>
    </div>
  );
}

type RunState = { kind: 'loading' } | { kind: 'loaded'; run: RunWithItems } | { kind: 'not-found' } | { kind: 'failed' };

// One run, opened from an appointment's history: its row with its items open.
function SingleRun({
  runId,
  timeZone,
  onSessionEnded,
  onHistory,
}: {
  runId: string;
  timeZone: string;
  onSessionEnded: () => void;
  onHistory: (linkId: string, opener: HTMLElement) => void;
}) {
  const [state, setState] = useState<RunState>({ kind: 'loading' });
  const [busy, setBusy] = useState(false);
  const [open, setOpen] = useState(true);

  const apply = useCallback(
    (answer: Awaited<ReturnType<typeof getRun>>) => {
      setBusy(false);
      switch (answer.kind) {
        case 'ok':
          setState({ kind: 'loaded', run: answer.value });
          break;
        case 'not-found':
          setState({ kind: 'not-found' });
          break;
        case 'signed-out':
          onSessionEnded();
          break;
        default:
          setState({ kind: 'failed' });
      }
    },
    [onSessionEnded],
  );

  const load = useCallback(() => getRun(runId).then(apply), [runId, apply]);

  useEffect(() => {
    void load();
  }, [load]);

  const back = (
    <Link className="flow-back" href="/activity">
      <Icon name="chev-left" size="xs" />
      {t('activity.run.back')}
    </Link>
  );

  switch (state.kind) {
    case 'loading':
      return (
        <>
          {back}
          <p className="flow-loading" role="status">
            <span className="spin" aria-hidden="true" />
            {t('activity.run.loading')}
          </p>
        </>
      );
    case 'not-found':
      return (
        <>
          {back}
          <EmptyState title={t('activity.run.gone')} body={t('activity.run.gone.body')} />
        </>
      );
    case 'failed':
      return (
        <>
          {back}
          <LoadFailed
            text={t('activity.run.failed')}
            busy={busy}
            onRetry={() => {
              setBusy(true);
              void load();
            }}
          />
        </>
      );
    default: {
      const run = state.run;
      const entry: RunEntry = { ...run, kind: 'run', items: null };
      return (
        <>
          {back}
          <section className="act-day" aria-labelledby="single-run-day">
            <h2 className="act-day-title" id="single-run-day">
              {dayHeading(run.startedAt, timeZone)}
            </h2>
            <ul className="card act-runs">
              <RunRow
                run={entry}
                timeZone={timeZone}
                expanded={open}
                details={{ kind: 'loaded', items: run.items }}
                givenItems={null}
                onToggle={() => setOpen(!open)}
                onRetryDetails={() => void load()}
                onHistory={onHistory}
              />
            </ul>
          </section>
          <p className="act-more-link">
            <Link href={`/activity?flow=${run.flowId}`}>{t('activity.run.moreOfFlow', { flow: run.flowName })}</Link>
          </p>
        </>
      );
    }
  }
}

type SearchState = { kind: 'waiting' } | { kind: 'loaded'; text: string; matches: SearchMatch[] } | { kind: 'failed' };

export const searchDelay = 300;

// The search by title, once the owner stopped typing for a moment; the flow and outcome filters apply to its matches.
// The matches of the text before stay while the next text is searched.
function Search({
  text,
  query,
  timeZone,
  onSessionEnded,
  onHistory,
}: {
  text: string;
  query: Query;
  timeZone: string;
  onSessionEnded: () => void;
  onHistory: (linkId: string, opener: HTMLElement) => void;
}) {
  const [state, setState] = useState<SearchState>({ kind: 'waiting' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    const timer = window.setTimeout(() => {
      void searchRuns(text).then((answer) => {
        if (!current) {
          return;
        }

        if (answer.kind === 'signed-out') {
          onSessionEnded();
        } else {
          setState(answer.kind === 'ok' ? { kind: 'loaded', text, matches: answer.value } : { kind: 'failed' });
        }
      });
    }, searchDelay);
    return () => {
      current = false;
      window.clearTimeout(timer);
    };
  }, [text, attempt, onSessionEnded]);

  if (state.kind === 'waiting') {
    return (
      <p className="flow-loading" role="status">
        <span className="spin" aria-hidden="true" />
        {t('activity.search.loading')}
      </p>
    );
  }

  if (state.kind === 'failed') {
    return (
      <LoadFailed
        text={t('activity.search.failed')}
        busy={false}
        onRetry={() => {
          setState({ kind: 'waiting' });
          setAttempt(attempt + 1);
        }}
      />
    );
  }

  const matches = state.matches.filter((match) => (query.flowId === null || match.flowId === query.flowId) && (!query.failed || match.item.action === 'failed'));
  return (
    <SearchResults
      text={state.text}
      pending={state.text !== text}
      matches={matches}
      limited={state.matches.length >= searchMaximumResults}
      filtered={query.flowId !== null || query.failed}
      timeZone={timeZone}
      onHistory={onHistory}
    />
  );
}
