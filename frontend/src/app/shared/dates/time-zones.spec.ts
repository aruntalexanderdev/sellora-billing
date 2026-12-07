import { describe, expect, it } from 'vitest';
import { automaticTimeZoneLabel, TIME_ZONE_OPTIONS, timeZoneOptions } from './time-zones';

describe('timeZoneOptions (#80)', () => {
  it('lists the supported zones', () => {
    expect(timeZoneOptions(null).map((o) => o.id)).toEqual(TIME_ZONE_OPTIONS.map((o) => o.id));
  });

  it('keeps a stored zone that is not in the list', () => {
    const ids = timeZoneOptions('Europe/London').map((o) => o.id);
    expect(ids).toContain('Europe/London');
    expect(ids.filter((id) => id === 'Asia/Dubai')).toHaveLength(1);
  });

  it('names the zone in effect on the automatic choice', () => {
    expect(automaticTimeZoneLabel('Asia/Kolkata')).toBe('Automatic (from country) — Asia/Kolkata');
    expect(automaticTimeZoneLabel(null)).toBe('Automatic (from country)');
  });
});
