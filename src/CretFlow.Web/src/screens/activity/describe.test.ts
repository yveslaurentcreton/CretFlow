import { describe, expect, it } from 'vitest';
import type { QuietEntry, RunEntry, RunItem, RunItemField } from '../../api/runs';
import { appendPage, countParts, describeItem, foldQuiet, formatInterval, reasonText, runExplanation } from './describe';

// A zone at UTC+2 all year, so the test does not depend on daylight saving or on the machine's zone.
const utcPlusTwo = 'Etc/GMT-2';

function item(overrides: Partial<RunItem> = {}): RunItem {
  return {
    id: '00000000-0000-0000-0000-000000000101',
    runId: '00000000-0000-0000-0000-000000000201',
    position: 0,
    recordedAt: '2026-12-10T09:00:00Z',
    action: 'updated',
    linkId: '00000000-0000-0000-0000-000000000301',
    nodeId: 'target',
    title: 'Weekly sync',
    eventStart: '2026-12-15T08:00:00Z',
    errorCode: null,
    fields: [],
    ...overrides,
  };
}

function field(name: RunItemField['field'], before: string | null, after: string | null, beforeKept = true): RunItemField {
  return { field: name, before, after, beforeKept };
}

const moved = field('time', '2026-12-15T08:00:00Z/2026-12-15T08:30:00Z', '2026-12-15T09:00:00Z/2026-12-15T09:30:00Z');

describe('describeItem', () => {
  it('describeItem_TimeMovedFrom0800To0900UtcInAZoneAtUtcPlusTwo_SaysMovedFrom1000To1100', () => {
    // Act
    const sentence = describeItem(item({ fields: [moved] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync moved from 10:00 to 11:00');
  });

  it('describeItem_MovedWithoutATitle_SaysAnEvent', () => {
    // Act
    const sentence = describeItem(item({ title: null, fields: [moved] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('An event moved from 10:00 to 11:00');
  });

  it('describeItem_MovedToAnotherDay_NamesBothDays', () => {
    // Arrange
    const change = field('time', '2026-12-15T08:00:00Z/2026-12-15T08:30:00Z', '2026-12-16T08:00:00Z/2026-12-16T08:30:00Z');

    // Act
    const sentence = describeItem(item({ fields: [change] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync moved from Tue 15 Dec 10:00 to Wed 16 Dec 10:00');
  });

  it('describeItem_OnlyTheEndChanged_SaysTheNewTime', () => {
    // Arrange
    const change = field('time', '2026-12-15T08:00:00Z/2026-12-15T08:30:00Z', '2026-12-15T08:00:00Z/2026-12-15T09:00:00Z');

    // Act
    const sentence = describeItem(item({ fields: [change] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync: time changed to Tue 15 Dec 10:00–11:00');
  });

  it('describeItem_TitleChangedWithTheEarlierTitleKept_SaysRenamedFromItToTheNewOne', () => {
    // Act
    const sentence = describeItem(item({ title: 'Weekly sync and demo', fields: [field('title', 'Weekly sync', 'Weekly sync and demo')] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync renamed to Weekly sync and demo');
  });

  it('describeItem_TitleWhoseEarlierValueWasNotKept_SaysRenamedToWithoutABefore', () => {
    // Act
    const sentence = describeItem(item({ title: 'Weekly sync and demo', fields: [field('title', null, 'Weekly sync and demo', false)] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Renamed to Weekly sync and demo');
  });

  it('describeItem_TitleAndLocationPastTheRetention_NeverSaysEmpty', () => {
    // Arrange
    const fields = [field('title', null, null, false), field('location', null, null, false)];

    // Act
    const sentence = describeItem(item({ title: null, fields }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('An event updated');
  });

  it('describeItem_LocationChanged_SaysTheNewLocation', () => {
    // Act
    const sentence = describeItem(item({ fields: [field('location', 'Room 4.11', 'Room 4.12')] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync: location changed to Room 4.12');
  });

  it('describeItem_InvitationAccepted_SaysTheResponseAndThatTheMarkWasRemoved', () => {
    // Act
    const sentence = describeItem(item({ fields: [field('responseState', 'notResponded', 'accepted')] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync: response accepted, unanswered mark removed');
  });

  it.each([
    ['created', 'Weekly sync created'],
    ['removed', 'Weekly sync removed'],
    ['retired', 'Weekly sync retired: left the window'],
    ['recreated', 'Weekly sync recreated after it was deleted in Google'],
    ['skipped', "Weekly sync not mirrored: left out by the flow's settings"],
  ] as const)('describeItem_Action%s_SaysWhatHappened', (action, expected) => {
    // Act
    const sentence = describeItem(item({ action }), utcPlusTwo);

    // Assert
    expect(sentence).toBe(expected);
  });

  it('describeItem_FailedItem_NamesTheCode', () => {
    // Act
    const sentence = describeItem(item({ action: 'failed', errorCode: 'google.403.rateLimitExceeded' }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync failed: google.403.rateLimitExceeded');
  });
});

describe('formatInterval', () => {
  it('formatInterval_AllDayEventOverThreeDays_NamesTheFirstAndLastDay', () => {
    // Act
    const text = formatInterval('2026-12-14/2026-12-17', utcPlusTwo);

    // Assert
    expect(text).toBe('Mon 14 Dec – Wed 16 Dec, all day');
  });

  it('formatInterval_AllDayEventOfOneDay_IsThatDay', () => {
    // Act
    const text = formatInterval('2026-12-14/2026-12-15', 'Pacific/Honolulu');

    // Assert
    expect(text).toBe('Mon 14 Dec, all day');
  });
});

function run(overrides: Partial<RunEntry> = {}): RunEntry {
  return {
    kind: 'run',
    id: '00000000-0000-0000-0000-000000000201',
    flowId: '00000000-0000-0000-0000-000000000041',
    flowName: 'Contoso to Clients',
    flowVersion: 7,
    reason: 'schedule',
    note: null,
    startedAt: '2026-12-10T09:00:00Z',
    durationMilliseconds: 1400,
    outcome: 'succeeded',
    counts: { read: 4, created: 0, updated: 0, removed: 0, retired: 0, recreated: 0, skipped: 0, failed: 0 },
    nodes: [],
    items: null,
    ...overrides,
  };
}

describe('runs', () => {
  it('reasonText_RunNotedDeltaRejected_ReadsRebaselineDeltaStateRejected', () => {
    // Act
    const text = reasonText(run({ reason: 'rebaseline', note: 'deltaRejected' }));

    // Assert
    expect(text).toBe('Re-baseline: delta state rejected');
  });

  it.each([
    ['schedule', 'Scheduled'],
    ['runNow', 'Run now'],
    ['rebaseline', 'Re-baseline'],
    ['retry', 'Retry'],
  ] as const)('reasonText_Reason%s_HasItsWord', (reason, expected) => {
    // Act
    const text = reasonText(run({ reason }));

    // Assert
    expect(text).toBe(expected);
  });

  it('countParts_TwoCreatedOneUpdatedOneFailed_ListsThoseCountsInOrder', () => {
    // Act
    const parts = countParts({ read: 9, created: 2, updated: 1, removed: 0, retired: 0, recreated: 0, skipped: 0, failed: 1 });

    // Assert
    expect(parts.map((part) => part.text)).toEqual(['2 created', '1 updated', '1 failed']);
  });

  it('runExplanation_RunThatCouldNotReadItsBatch_SaysNothingChanged', () => {
    // Act
    const text = runExplanation(run({ outcome: 'failed', nodes: [{ nodeId: 'source', position: 0, counts: run().counts, durationMilliseconds: 10, outcome: 'failed' }] }));

    // Assert
    expect(text).toBe('The calendar could not be read, so nothing changed. The next run tries again.');
  });
});

describe('appendPage', () => {
  const quiet = (runs: number, lastRunAt: string): QuietEntry => ({
    kind: 'quiet',
    flowId: '00000000-0000-0000-0000-000000000041',
    flowName: 'Contoso to Clients',
    hourStart: '2026-12-10T09:00:00Z',
    runs,
    lastRunAt,
  });

  it('appendPage_QuietHourCutByThePageEnd_JoinsTheEntryAlreadyShown', () => {
    // Arrange
    const shown = [run({ id: '00000000-0000-0000-0000-000000000202', startedAt: '2026-12-10T10:00:00Z' }), quiet(12, '2026-12-10T09:58:00Z')];

    // Act
    const merged = appendPage(shown, { entries: [quiet(18, '2026-12-10T09:30:00Z'), run({ startedAt: '2026-12-10T08:00:00Z' })], next: null });

    // Assert
    expect(merged).toHaveLength(3);
    expect(merged[1]).toEqual(quiet(30, '2026-12-10T09:58:00Z'));
  });

  it('appendPage_QuietHourOfAnotherFlow_StaysItsOwnEntry', () => {
    // Arrange
    const shown = [quiet(12, '2026-12-10T09:58:00Z')];

    // Act
    const merged = appendPage(shown, { entries: [{ ...quiet(3, '2026-12-10T09:30:00Z'), flowId: '00000000-0000-0000-0000-000000000042' }], next: null });

    // Assert
    expect(merged).toHaveLength(2);
  });
});

describe('foldQuiet', () => {
  const quiet = (flowId: string, hour: number): QuietEntry => ({
    kind: 'quiet',
    flowId,
    flowName: 'Contoso to Clients',
    hourStart: `2026-12-10T0${hour}:00:00Z`,
    runs: 30,
    lastRunAt: `2026-12-10T0${hour}:58:00Z`,
  });
  const contoso = '00000000-0000-0000-0000-000000000041';
  const fabrikam = '00000000-0000-0000-0000-000000000042';

  it('foldQuiet_HoursOfOneFlowInARow_AreOneEntryFromTheFirstHourToTheLastRun', () => {
    // Act
    const folded = foldQuiet([quiet(contoso, 9), quiet(contoso, 8), quiet(contoso, 7)], 'UTC');

    // Assert
    expect(folded).toEqual([{ ...quiet(contoso, 9), runs: 90, hourStart: '2026-12-10T07:00:00Z' }]);
  });

  it('foldQuiet_AnotherFlowOrARunBetween_KeepsTheHoursApart', () => {
    // Act
    const folded = foldQuiet([quiet(contoso, 9), quiet(fabrikam, 8), quiet(contoso, 7), run({ startedAt: '2026-12-10T06:30:00Z' }), quiet(contoso, 5)], 'UTC');

    // Assert
    expect(folded).toHaveLength(5);
  });
});
