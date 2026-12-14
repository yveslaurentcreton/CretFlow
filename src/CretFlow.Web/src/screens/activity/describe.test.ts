import { describe, expect, it } from 'vitest';
import type { QuietEntry, RunEntry, RunItem, RunItemField } from '../../api/runs';
import { appendPage, countParts, dayHeading, describeItem, failureNext, failureReason, foldQuiet, formatInterval, nodeText, reasonText, runExplanation } from './describe';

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
    note: null,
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
    [{ action: 'updated', note: 'editedInGoogle' }, 'Weekly sync overwritten after it was edited in Google'],
    [{ action: 'removed', note: 'orphan', title: null, linkId: null }, 'Orphan removed from Google'],
    [{ action: 'recreated', note: 'deletedInGoogle' }, 'Weekly sync recreated after it was deleted in Google'],
  ] as const)('describeItem_TargetCheckItem%#_HasItsOwnSentence', (overrides, expected) => {
    // Act
    const sentence = describeItem(item({ ...overrides, fields: [] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe(expected);
  });

  it('describeItem_MirrorWrittenOverAfterAnEditInGoogle_SaysItWasOverwritten', () => {
    // Act
    const sentence = describeItem(item({ note: 'editedInGoogle', fields: [] }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync overwritten after it was edited in Google');
  });

  it('describeItem_OrphanRemoved_SaysAnOrphanWasRemovedFromGoogle', () => {
    // Act
    const sentence = describeItem(item({ action: 'removed', note: 'orphan', title: null, linkId: null }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Orphan removed from Google');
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

  it('describeItem_FailedItem_SaysWhyInPlainWords', () => {
    // Act
    const sentence = describeItem(item({ action: 'failed', errorCode: 'google.403.rateLimitExceeded' }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync failed: Google Calendar asked CretFlow to slow down');
  });

  // Added in the review: a title recorded as the starting value (its earlier value not kept) does not say it changed.
  it('describeItem_LocationChangedAndATitleWhoseEarlierValueWasNotKept_SaysTheLocationChange', () => {
    // Act
    const sentence = describeItem(
      item({ fields: [field('title', null, 'Weekly sync', false), field('location', 'Room 1', 'Room 2')] }),
      utcPlusTwo,
    );

    // Assert
    expect(sentence).toBe('Weekly sync: location changed to Room 2');
  });
});

// Every code the backend writes on a failed item or a failed run (S-024, S-044, S-045, S-047, and S-026's retry step),
// with the words the screen shows for it. No code reaches a sentence.
const codes: [string, string][] = [
  ['google.unavailable', 'Google Calendar did not answer'],
  ['google.503', 'Google Calendar did not answer'],
  ['google.429', 'Google Calendar asked CretFlow to slow down'],
  ['google.403.rateLimitExceeded', 'Google Calendar asked CretFlow to slow down'],
  ['google.403.userRateLimitExceeded', 'Google Calendar asked CretFlow to slow down'],
  ['google.403.quotaExceeded', 'Google Calendar’s usage limit was reached'],
  ['google.401', 'Google no longer accepts the connection’s sign-in'],
  ['google.404', 'the event was gone from Google'],
  ['google.410', 'the event was gone from Google'],
  ['google.409', 'Google already had an event with this event’s id'],
  ['google.412', 'the event changed in Google while CretFlow wrote it'],
  ['google.generationsExhausted', 'Google refused every new copy of this event'],
  ['google.unexpected', 'Google Calendar gave an answer CretFlow could not read'],
  ['google.400.invalid', 'Google Calendar refused the write'],
  ['google.403.forbidden', 'Google Calendar refused the write'],
  ['graph.unavailable', 'Microsoft 365 did not answer'],
  ['graph.401', 'Microsoft 365 no longer accepts the connection’s sign-in'],
  ['sourceReauthorization', 'Microsoft 365 no longer accepts the connection’s sign-in'],
  ['graph.syncStateRejected', 'Microsoft 365 no longer knew where the last read ended'],
  ['graph.403.ErrorAccessDenied', 'Microsoft 365 refused to give this appointment'],
  ['graph.404', 'Microsoft 365 refused to give this appointment'],
  ['token.unavailable', 'CretFlow could not get access for the connection'],
  ['connection.notConnected', 'the connection is not signed in'],
  ['throttleBudgetSpent', 'Microsoft 365 asked CretFlow to wait longer than one run may'],
  ['read.HttpRequestException', 'CretFlow ran into an unexpected error'],
  ['shape.InvalidOperationException', 'CretFlow ran into an unexpected error'],
  ['apply.DbUpdateException', 'CretFlow ran into an unexpected error'],
  ['retry.otherSourceKey', 'CretFlow ran into an unexpected error'],
  ['badRequest', 'CretFlow ran into an unexpected error'],
];

describe('failures', () => {
  it.each(codes)('failureReason_%s_IsPlainWords', (code, expected) => {
    // Act
    const reason = failureReason(code);

    // Assert
    expect(reason).toBe(expected);
  });

  it.each([
    ['google.401', 'Sign the connection in again under Connections. CretFlow then tries the item again.'],
    ['graph.401', 'Sign the connection in again under Connections. CretFlow then tries the item again.'],
    ['connection.notConnected', 'Sign the connection in again under Connections. CretFlow then tries the item again.'],
    ['google.403.rateLimitExceeded', 'CretFlow tries it again in later runs. If it keeps failing, the flow asks for your attention.'],
    ['apply.DbUpdateException', 'CretFlow tries it again in later runs. If it keeps failing, the flow asks for your attention.'],
  ])('failureNext_%s_SaysWhatHappensNext', (code, expected) => {
    // Act
    const next = failureNext(code);

    // Assert
    expect(next).toBe(expected);
  });

  it('describeItem_FailedItemWithoutACode_SaysAnUnexpectedError', () => {
    // Act
    const sentence = describeItem(item({ action: 'failed', errorCode: null }), utcPlusTwo);

    // Assert
    expect(sentence).toBe('Weekly sync failed: CretFlow ran into an unexpected error');
  });

  it('nodeText_StepWithoutAName_IsNoRawId', () => {
    // Act
    const text = nodeText('node-7');

    // Assert
    expect(text).toBe('running a step of the flow');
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

  it.each([
    ['sourceReauthorization', 'The Microsoft 365 connection must be signed in again. The flow is paused until then: open Connections.'],
    ['targetReauthorization', 'The Google connection must be signed in again. The flow is paused until then: open Connections.'],
    ['googleQuota', 'Google Calendar’s usage limit was reached. The flow is paused and does not resume by itself: open the flow to see what to do.'],
    ['targetCalendarMissing', 'The Google calendar this flow writes to no longer exists. The flow is paused: restore the calendar in Google and resume the flow, or delete the flow and create a new one for another calendar.'],
    [null, 'The run paused the flow. Open the flow to see why.'],
  ])('runExplanation_RunPausedWithTheNote%s_SaysWhyAndWhatToDo', (note, expected) => {
    // Act
    const text = runExplanation(run({ outcome: 'paused', note }));

    // Assert
    expect(text).toBe(expected);
  });

  it('runExplanation_RunHeldByTheGuard_SaysNothingWasRemovedAndWhereToChoose', () => {
    // Act
    const text = runExplanation(run({ outcome: 'held', note: 'removalsHeld' }));

    // Assert
    expect(text).toBe('More mirrored events would be removed than the guard allows. Nothing was removed, and the flow is paused until you decide: open the flow to see what to do.');
  });

  it('runExplanation_RunWhoseCheckLeftTheOrphans_SaysTheyWereLeftAndWhereToLook', () => {
    // Act
    const text = runExplanation(run({ outcome: 'succeeded', note: 'orphansKept' }));

    // Assert
    expect(text).toBe(
      'The daily check found more events tagged as this flow’s mirrors without a link than the guard allows. CretFlow left all of them on Google: see Needs your attention.',
    );
  });

  it('runExplanation_RunWithFailedItemsWhoseCheckLeftTheOrphans_SaysBoth', () => {
    // Act
    const text = runExplanation(run({ outcome: 'failedItems', note: 'orphansKept' }));

    // Assert
    expect(text).toBe(
      'The other items were applied; the failed ones are tried again in later runs. The daily check found more events tagged as this flow’s mirrors without a link than the guard allows. CretFlow left all of them on Google: see Needs your attention.',
    );
  });

  it('runExplanation_ReadFailedWithACode_SaysWhyInPlainWords', () => {
    // Act
    const text = runExplanation(run({ outcome: 'failed', note: 'graph.unavailable', nodes: [{ nodeId: 'source', position: 0, counts: run().counts, durationMilliseconds: 10, outcome: 'failed' }] }));

    // Assert
    expect(text).toBe('The calendar could not be read: Microsoft 365 did not answer. Nothing changed; the next run tries again.');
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

  it('foldQuiet_ARunBetween_KeepsTheHoursApart', () => {
    // Act
    const folded = foldQuiet([quiet(contoso, 9), quiet(contoso, 8), run({ startedAt: '2026-12-10T07:30:00Z' }), quiet(contoso, 7)], 'UTC');

    // Assert
    expect(folded).toHaveLength(3);
  });

  // Added in the review: with two flows the quiet hours alternate; each flow's quiet hours are still one line.
  it('foldQuiet_QuietHoursOfTwoFlowsInTurn_AreOneLinePerFlowUntilARunComes', () => {
    // Act
    const folded = foldQuiet(
      [quiet(contoso, 9), quiet(fabrikam, 9), quiet(contoso, 8), quiet(fabrikam, 8), run({ startedAt: '2026-12-10T07:30:00Z' }), quiet(contoso, 7), quiet(fabrikam, 7)],
      'UTC',
    );

    // Assert
    expect(folded.map((entry) => (entry.kind === 'quiet' ? `${entry.flowId.slice(-2)}:${entry.runs}` : 'run'))).toEqual(['41:60', '42:60', 'run', '41:30', '42:30']);
  });

  it('foldQuiet_HoursOnTwoDays_StayApart', () => {
    // Arrange
    const late: QuietEntry = { ...quiet(contoso, 0), hourStart: '2026-12-10T00:00:00Z', lastRunAt: '2026-12-10T00:58:00Z' };
    const before: QuietEntry = { ...quiet(contoso, 0), hourStart: '2026-12-09T23:00:00Z', lastRunAt: '2026-12-09T23:58:00Z' };

    // Act
    const folded = foldQuiet([late, before], 'UTC');

    // Assert
    expect(folded).toHaveLength(2);
  });
});

describe('dayHeading', () => {
  // Added in the review: the day after a 23-hour day (the clock went forward) has its yesterday 24 hours and more back.
  it('dayHeading_JustAfterMidnightFollowingTheClockChange_SaysYesterdayForTheDayBefore', () => {
    // Arrange
    const now = new Date('2027-03-28T22:30:00Z'); // 00:30 on Monday 29 March in Brussels

    // Act
    const heading = dayHeading('2027-03-28T10:00:00Z', 'Europe/Brussels', now);
    const dayBefore = dayHeading('2027-03-27T12:00:00Z', 'Europe/Brussels', now);

    // Assert
    expect(heading).toBe('Yesterday');
    expect(dayBefore).toBe('Saturday 27 March');
  });
});
