import { afterEach, describe, expect, it, vi } from 'vitest';
import { limitsOf } from '../screens/flows/values';
import { listNodeTypes } from './flows';

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('listNodeTypes', () => {
  it('listNodeTypes_FlowSettingsDeclared_GivesTheFormTheGuardsRange', async () => {
    // Arrange
    const integer = (minimum: number, maximum: number) => ({ type: 'integer', minimum, maximum });
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        Response.json({
          nodeTypes: [{ key: 'microsoft365.calendar.changes', settingsSchema: { type: 'object', properties: { daysAhead: integer(1, 365) } } }],
          flowSettings: {
            settingsSchema: { type: 'object', properties: { guard: { type: 'object', properties: { minimum: integer(1, 10000), percent: integer(1, 100) } } } },
            defaultSettings: { guard: { minimum: 20, percent: 25 } },
          },
        }),
      ),
    );

    // Act
    const answer = await listNodeTypes();

    // Assert
    expect(answer.kind).toBe('ok');
    const limits = answer.kind === 'ok' ? limitsOf(answer.value) : {};
    expect(limits).toEqual({ daysAhead: { minimum: 1, maximum: 365 }, guardMinimum: { minimum: 1, maximum: 10000 }, guardPercent: { minimum: 1, maximum: 100 } });
  });
});
