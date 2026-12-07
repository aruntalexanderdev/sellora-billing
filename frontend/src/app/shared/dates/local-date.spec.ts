import { describe, expect, it } from 'vitest';
import { localDate, toLocalDate } from './local-date';

describe('localDate (#80)', () => {
  it('uses the local calendar date, not the UTC one', () => {
    // 00:30 local on 1 April: in any zone east of UTC this instant is still 31 March in UTC.
    const justAfterMidnight = new Date(2026, 3, 1, 0, 30);
    expect(localDate(justAfterMidnight)).toBe('2026-04-01');
  });

  it('is the last day just before local midnight', () => {
    expect(localDate(new Date(2026, 2, 31, 23, 59))).toBe('2026-03-31');
  });

  it('zero-pads month and day', () => {
    expect(toLocalDate(new Date(2026, 0, 5))).toBe('2026-01-05');
  });
});
