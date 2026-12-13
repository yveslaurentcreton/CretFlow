import type { HistoryEntry, QuietEntry, Run, RunCounts, RunItem, RunItemField, RunOutcome, RunPage } from '../../api/runs';
import { t, type MessageKey } from '../../messages/messages';

// The words of the activity screen: the readable sentence of an item, built from its action and its changed fields
// (REQ-049), the reason and outcome of a run, its counts and the explanation of an error code. Times are shown in the
// time zone given, the browser's on the screen.

export function browserTimeZone(): string {
  return Intl.DateTimeFormat().resolvedOptions().timeZone;
}

// A time interval as the server records it: two ISO 8601 moments in UTC, or two dates for an all-day event, whose end
// is the day after the last day.
type Moment = { kind: 'time'; at: Date } | { kind: 'date'; day: Date };
type Interval = { start: Moment; end: Moment };

const datePattern = /^\d{4}-\d{2}-\d{2}$/;

function momentOf(text: string): Moment | null {
  if (datePattern.test(text)) {
    return { kind: 'date', day: new Date(`${text}T00:00:00Z`) };
  }

  const at = new Date(text);
  return Number.isNaN(at.getTime()) ? null : { kind: 'time', at };
}

export function intervalOf(text: string | null): Interval | null {
  if (text === null) {
    return null;
  }

  const [start, end] = text.split('/');
  const from = start === undefined ? null : momentOf(start);
  const to = end === undefined ? null : momentOf(end);
  return from === null || to === null ? null : { start: from, end: to };
}

function formatter(timeZone: string, options: Intl.DateTimeFormatOptions): Intl.DateTimeFormat {
  return new Intl.DateTimeFormat('en-GB', { ...options, timeZone });
}

function clock(at: Date, timeZone: string): string {
  return formatter(timeZone, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(at);
}

function day(at: Date, timeZone: string): string {
  return formatter(timeZone, { weekday: 'short', day: 'numeric', month: 'short' }).format(at);
}

// The day of a moment in a zone, as yyyy-mm-dd, to compare days.
function dayKey(at: Date, timeZone: string): string {
  return formatter(timeZone, { year: 'numeric', month: '2-digit', day: '2-digit' }).format(at);
}

const dayInMilliseconds = 24 * 60 * 60 * 1000;

function lastDay(interval: Interval): Date | null {
  if (interval.start.kind !== 'date' || interval.end.kind !== 'date') {
    return null;
  }

  const last = new Date(interval.end.day.getTime() - dayInMilliseconds);
  return last.getTime() > interval.start.day.getTime() ? last : null;
}

// "Tue 15 Dec 10:00–11:00", "Tue 15 Dec 23:00 – Wed 16 Dec 01:00", "Tue 15 Dec, all day", "Mon 14 – Wed 16 Dec, all day".
export function formatInterval(text: string | null, timeZone: string): string | null {
  const interval = intervalOf(text);
  if (interval === null) {
    return null;
  }

  const { start, end } = interval;
  if (start.kind === 'date') {
    const last = lastDay(interval);
    const first = day(start.day, 'UTC');
    return last === null ? t('activity.time.allDay', { day: first }) : t('activity.time.allDays', { from: first, to: day(last, 'UTC') });
  }

  if (end.kind !== 'time') {
    return `${day(start.at, timeZone)} ${clock(start.at, timeZone)}`;
  }

  if (dayKey(start.at, timeZone) === dayKey(end.at, timeZone)) {
    return t('activity.time.range', { day: day(start.at, timeZone), from: clock(start.at, timeZone), to: clock(end.at, timeZone) });
  }

  return t('activity.time.span', { from: `${day(start.at, timeZone)} ${clock(start.at, timeZone)}`, to: `${day(end.at, timeZone)} ${clock(end.at, timeZone)}` });
}

// The start of an item's event, "Tue 15 Dec 10:00", for an item that recorded no time field.
export function formatEventStart(at: string, timeZone: string): string {
  const value = new Date(at);
  return `${day(value, timeZone)} ${clock(value, timeZone)}`;
}

// The two ends of a move: only the clock when both starts are on the same day, else the day too.
function moveEnds(before: Interval, after: Interval, timeZone: string): { from: string; to: string } | null {
  const from = before.start;
  const to = after.start;
  if (from.kind === 'time' && to.kind === 'time') {
    if (from.at.getTime() === to.at.getTime()) {
      return null;
    }

    const sameDay = dayKey(from.at, timeZone) === dayKey(to.at, timeZone);
    return sameDay
      ? { from: clock(from.at, timeZone), to: clock(to.at, timeZone) }
      : { from: `${day(from.at, timeZone)} ${clock(from.at, timeZone)}`, to: `${day(to.at, timeZone)} ${clock(to.at, timeZone)}` };
  }

  if (from.kind === 'date' && to.kind === 'date') {
    return from.day.getTime() === to.day.getTime() ? null : { from: day(from.day, 'UTC'), to: day(to.day, 'UTC') };
  }

  const side = (moment: Moment) =>
    moment.kind === 'date' ? t('activity.time.allDay', { day: day(moment.day, 'UTC') }) : `${day(moment.at, timeZone)} ${clock(moment.at, timeZone)}`;
  return { from: side(from), to: side(to) };
}

const responseKeys: Record<string, MessageKey> = {
  none: 'activity.response.none',
  organizer: 'activity.response.organizer',
  tentativelyAccepted: 'activity.response.tentativelyAccepted',
  accepted: 'activity.response.accepted',
  declined: 'activity.response.declined',
  notResponded: 'activity.response.notResponded',
};

export function responseText(state: string): string {
  const key = responseKeys[state];
  return key === undefined ? state : t(key);
}

function subjectOf(item: RunItem): string {
  return item.title ?? t('activity.subject.unknown');
}

// A field that says what changed: its earlier value was kept. A field whose earlier value was not kept does not say
// whether it changed.
function changed(field: RunItemField | undefined): field is RunItemField {
  return field !== undefined && field.beforeKept;
}

function fieldOf(item: RunItem, name: RunItemField['field']): RunItemField | undefined {
  return item.fields.find((field) => field.field === name);
}

// The sentence of an update: the most telling change of its fields, in the order time, title, location, response.
function describeUpdate(item: RunItem, timeZone: string): string {
  const subject = subjectOf(item);
  const time = fieldOf(item, 'time');
  if (changed(time)) {
    const before = intervalOf(time.before);
    const after = intervalOf(time.after);
    if (before !== null && after !== null) {
      const ends = moveEnds(before, after, timeZone);
      if (ends !== null) {
        return t('activity.sentence.moved', { subject, ...ends });
      }

      const now = formatInterval(time.after, timeZone);
      if (now !== null) {
        return t('activity.sentence.retimed', { subject, time: now });
      }
    }
  }

  const title = fieldOf(item, 'title');
  if (title !== undefined && title.after !== null && title.before !== title.after) {
    // The title before only when it was kept; never "renamed from empty".
    return title.beforeKept && title.before !== null
      ? t('activity.sentence.renamed', { subject: title.before, title: title.after })
      : t('activity.sentence.renamedTo', { title: title.after });
  }

  const location = fieldOf(item, 'location');
  if (changed(location)) {
    if (location.after === null) {
      return t('activity.sentence.locationNotKept', { subject });
    }

    return location.before === null
      ? t('activity.sentence.locationAdded', { subject, location: location.after })
      : t('activity.sentence.location', { subject, location: location.after });
  }

  const response = fieldOf(item, 'responseState');
  if (changed(response) && response.after !== null) {
    const state = responseText(response.after);
    return response.before === 'notResponded' && response.after !== 'notResponded'
      ? t('activity.sentence.responseMarkRemoved', { subject, state })
      : t('activity.sentence.response', { subject, state });
  }

  return t('activity.sentence.updated', { subject });
}

// "Weekly sync moved from 10:00 to 11:00", "An event removed", "Weekly sync failed: google.403.rateLimitExceeded".
export function describeItem(item: RunItem, timeZone: string): string {
  const subject = subjectOf(item);
  switch (item.action) {
    case 'created':
      return t('activity.sentence.created', { subject });
    case 'updated':
      return describeUpdate(item, timeZone);
    case 'removed':
      return t('activity.sentence.removed', { subject });
    case 'retired':
      return t('activity.sentence.retired', { subject });
    case 'recreated':
      return t('activity.sentence.recreated', { subject });
    case 'skipped':
      return t('activity.sentence.skipped', { subject });
    case 'failed':
      return t('activity.sentence.failed', { subject, code: item.errorCode ?? t('activity.error.noCode') });
    default:
      return t('activity.sentence.updated', { subject });
  }
}

// What an error code means, in plain words; null for a code without an explanation, which is shown as it is.
export function explainError(code: string | null): string | null {
  if (code === null) {
    return null;
  }

  const [family, status] = code.split('.');
  if (family === 'google') {
    if (status === 'unavailable') {
      return t('activity.error.googleUnavailable');
    }

    if (status === '429' || code.includes('rateLimitExceeded') || code.includes('userRateLimitExceeded')) {
      return t('activity.error.googleSlowDown');
    }

    if (status === '412') {
      return t('activity.error.googleChanged');
    }

    if (status === 'generationsExhausted') {
      return t('activity.error.googleGenerations');
    }

    return t('activity.error.google');
  }

  if (family === 'graph') {
    return status === 'unavailable' ? t('activity.error.graphUnavailable') : t('activity.error.graph');
  }

  if (family === 'token') {
    return t('activity.error.token');
  }

  if (family === 'read' || family === 'shape' || family === 'apply') {
    return t('activity.error.unexpected');
  }

  return null;
}

const reasonKeys: Record<string, MessageKey> = {
  schedule: 'activity.reason.schedule',
  runNow: 'activity.reason.runNow',
  rebaseline: 'activity.reason.rebaseline',
  retry: 'activity.reason.retry',
};

// A snapshot that the rejected delta state forced reads as such, whatever started the run (REQ-026).
export function reasonText(run: Pick<Run, 'reason' | 'note'>): string {
  if (run.note === 'deltaRejected') {
    return t('activity.reason.deltaRejected');
  }

  const key = reasonKeys[run.reason];
  return key === undefined ? run.reason : t(key);
}

export type Tone = 'ok' | 'warn' | 'danger' | 'neutral' | 'accent';

const outcomes: Record<RunOutcome, { key: MessageKey; tone: Tone }> = {
  succeeded: { key: 'activity.outcome.succeeded', tone: 'ok' },
  failedItems: { key: 'activity.outcome.failedItems', tone: 'danger' },
  held: { key: 'activity.outcome.held', tone: 'warn' },
  paused: { key: 'activity.outcome.paused', tone: 'warn' },
  throttled: { key: 'activity.outcome.throttled', tone: 'warn' },
  failed: { key: 'activity.outcome.failed', tone: 'danger' },
  interrupted: { key: 'activity.outcome.interrupted', tone: 'neutral' },
  running: { key: 'activity.outcome.running', tone: 'accent' },
};

export function outcomeOf(outcome: RunOutcome): { text: string; tone: Tone } {
  const known = outcomes[outcome] ?? { key: 'activity.outcome.interrupted', tone: 'neutral' };
  return { text: t(known.key), tone: known.tone };
}

// Why a run ended as it did, for the outcomes that need a word; null for a run that did its work.
export function runExplanation(run: Pick<Run, 'outcome' | 'note' | 'nodes'>): string | null {
  switch (run.outcome) {
    case 'failed': {
      if (run.note === 'definitionNotRunnable') {
        return t('activity.explain.definitionNotRunnable');
      }

      const stopped = run.nodes.find((node) => node.outcome === 'failed');
      return stopped === undefined || stopped.position === 0 ? t('activity.explain.readFailed') : t('activity.explain.failedAt', { step: nodeText(stopped.nodeId) });
    }
    case 'failedItems':
      return t('activity.explain.failedItems');
    case 'held':
      return t('activity.explain.held');
    case 'paused':
      return t('activity.explain.paused');
    case 'throttled':
      return t('activity.explain.throttled');
    case 'interrupted':
      return t('activity.explain.interrupted');
    default:
      return null;
  }
}

const nodeKeys: Record<string, MessageKey> = {
  source: 'activity.node.source',
  shape: 'activity.node.shape',
  target: 'activity.node.target',
};

export function nodeText(nodeId: string): string {
  const key = nodeKeys[nodeId];
  return key === undefined ? nodeId : t(key);
}

export type CountPart = { key: keyof RunCounts; count: number; text: string };

const countKeys: [keyof RunCounts, MessageKey][] = [
  ['created', 'activity.count.created'],
  ['updated', 'activity.count.updated'],
  ['removed', 'activity.count.removed'],
  ['retired', 'activity.count.retired'],
  ['recreated', 'activity.count.recreated'],
  ['skipped', 'activity.count.skipped'],
  ['failed', 'activity.count.failed'],
];

// "2 created", "1 updated", "1 failed": the counts that are not zero, in that order.
export function countParts(counts: RunCounts): CountPart[] {
  return countKeys.filter(([key]) => counts[key] > 0).map(([key, message]) => ({ key, count: counts[key], text: t(message, { count: counts[key] }) }));
}

export function itemCount(counts: RunCounts): number {
  return countKeys.reduce((total, [key]) => total + counts[key], 0);
}

export function formatDuration(milliseconds: number | null): string | null {
  if (milliseconds === null) {
    return null;
  }

  if (milliseconds < 1000) {
    return t('activity.duration.ms', { value: Math.max(0, Math.round(milliseconds)) });
  }

  const seconds = milliseconds / 1000;
  if (seconds < 60) {
    return t('activity.duration.s', { value: seconds < 10 ? seconds.toFixed(1) : Math.round(seconds) });
  }

  const whole = Math.round(seconds);
  return t('activity.duration.min', { minutes: Math.floor(whole / 60), seconds: whole % 60 });
}

export function formatClock(at: string, timeZone: string): string {
  return clock(new Date(at), timeZone);
}

// "Today", "Yesterday", or "Monday 7 December" (with the year when it is not this year).
export function dayHeading(at: string, timeZone: string, now: Date = new Date()): string {
  const value = new Date(at);
  const key = dayKey(value, timeZone);
  if (key === dayKey(now, timeZone)) {
    return t('activity.day.today');
  }

  if (key === dayKey(new Date(now.getTime() - dayInMilliseconds), timeZone)) {
    return t('activity.day.yesterday');
  }

  const sameYear = formatter(timeZone, { year: 'numeric' }).format(value) === formatter(timeZone, { year: 'numeric' }).format(now);
  return formatter(timeZone, sameYear ? { weekday: 'long', day: 'numeric', month: 'long' } : { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }).format(value);
}

export function entryDayKey(entry: HistoryEntry, timeZone: string): string {
  return dayKey(new Date(entry.kind === 'run' ? entry.startedAt : entry.lastRunAt), timeZone);
}

export function entryMoment(entry: HistoryEntry): string {
  return entry.kind === 'run' ? entry.startedAt : entry.lastRunAt;
}

export function quietText(entry: QuietEntry, timeZone: string): string {
  return entry.runs === 1
    ? t('activity.quiet.one', { time: formatClock(entry.lastRunAt, timeZone) })
    : t('activity.quiet.many', { count: entry.runs, from: formatClock(entry.hourStart, timeZone), to: formatClock(entry.lastRunAt, timeZone) });
}

function quietKey(entry: QuietEntry): string {
  return `${entry.flowId}|${new Date(entry.hourStart).getTime()}`;
}

// Adds the next page to the entries already shown. A page's end can cut a quiet hour in two: its rest, on the next
// page, joins the entry already shown for that flow and hour.
export function appendPage(shown: HistoryEntry[], page: RunPage): HistoryEntry[] {
  const quiet = new Map<string, number>();
  shown.forEach((entry, index) => {
    if (entry.kind === 'quiet') {
      quiet.set(quietKey(entry), index);
    }
  });

  const merged = [...shown];
  for (const entry of page.entries) {
    const at = entry.kind === 'quiet' ? quiet.get(quietKey(entry)) : undefined;
    if (entry.kind === 'quiet' && at !== undefined) {
      const earlier = merged[at] as QuietEntry;
      merged[at] = {
        ...earlier,
        runs: earlier.runs + entry.runs,
        lastRunAt: new Date(entry.lastRunAt) > new Date(earlier.lastRunAt) ? entry.lastRunAt : earlier.lastRunAt,
      };
      continue;
    }

    if (entry.kind === 'quiet') {
      quiet.set(quietKey(entry), merged.length);
    }

    merged.push(entry);
  }

  return merged;
}

// Shows quiet hours of one flow that follow each other in the list, with nothing between them and on the same day, as
// one row: a quiet day is one line per flow, not one per hour.
export function foldQuiet(entries: HistoryEntry[], timeZone: string): HistoryEntry[] {
  const folded: HistoryEntry[] = [];
  for (const entry of entries) {
    const last = folded[folded.length - 1];
    if (entry.kind === 'quiet' && last?.kind === 'quiet' && last.flowId === entry.flowId && entryDayKey(last, timeZone) === entryDayKey(entry, timeZone)) {
      folded[folded.length - 1] = {
        ...last,
        runs: last.runs + entry.runs,
        hourStart: new Date(entry.hourStart) < new Date(last.hourStart) ? entry.hourStart : last.hourStart,
        lastRunAt: new Date(entry.lastRunAt) > new Date(last.lastRunAt) ? entry.lastRunAt : last.lastRunAt,
      };
      continue;
    }

    folded.push(entry);
  }

  return folded;
}
