import { describe, expect, it } from 'vitest';
import {
  DEFAULT_WIZARD_SETUP,
  applyBlockedReason,
  buildPreviewRequest,
  canContinueRun,
  countdownLabel,
  percentError,
  rangeDays,
  rangeHint,
  resultSummary,
  roundingLabel,
  sourceLabel,
  validateSetup,
} from './margin-tools.helpers';

const setup = (over = {}) => ({ ...DEFAULT_WIZARD_SETUP, percent: 25, reason: 'Diwali', ...over });

describe('validateSetup', () => {
  it('accepts a complete percent run', () => {
    expect(validateSetup(setup())).toEqual({});
  });

  it('requires a reason and a percent for percent methods', () => {
    expect(validateSetup(setup({ reason: '  ', percent: null }))).toMatchObject({ reason: 'A reason is required.', percent: 'Enter a percent.' });
  });

  it('mirrors the server percent ranges per method', () => {
    expect(percentError('OverCost', -1)).toContain('between 0 and 1000');
    expect(percentError('BelowMrp', 100)).toContain('99.9999');
    expect(percentError('AdjustPercent', -5)).toBeNull();
    expect(percentError('AdjustPercent', -100)).not.toBeNull();
    expect(percentError('OverCost', 1.00001)).toContain('4 decimal');
    expect(percentError('MarkupRule', null)).toBeNull();
  });

  it('rejects uncategorised with a category or with a markup-rule run', () => {
    expect(validateSetup(setup({ uncategorised: true, categoryId: 'c1' }))['filters']).toContain('Uncategorised');
    expect(validateSetup(setup({ uncategorised: true, method: 'MarkupRule' }))['filters']).toContain('Markup rules need a category');
  });
});

describe('buildPreviewRequest', () => {
  it('sends company scope as a null branch and trims text filters', () => {
    const r = buildPreviewRequest(setup({ search: ' rice ', supplierId: 's1', categoryId: 'c1', roundingMode: 'Nearest1', roundingDirection: 'Up' }));
    expect(r).toMatchObject({
      level: 'Retail', branchId: null, method: 'OverCost', percent: 25, roundingMode: 'Nearest1', roundingDirection: 'Up', reason: 'Diwali',
      filters: { categoryId: 'c1', subcategoryId: null, uncategorised: false, supplierId: 's1', search: 'rice' },
    });
  });

  it('sends the branch id, no direction without rounding, and nothing for a rule run', () => {
    expect(buildPreviewRequest(setup({ scopeId: 'b1' })).branchId).toBe('b1');
    expect(buildPreviewRequest(setup()).roundingDirection).toBeNull();
    const rule = buildPreviewRequest(setup({ method: 'MarkupRule', roundingMode: 'Nearest1' }));
    expect(rule).toMatchObject({ percent: null, roundingMode: null, roundingDirection: null });
  });

  it('drops the category when uncategorised is chosen', () => {
    expect(buildPreviewRequest(setup({ uncategorised: true, categoryId: 'c1' })).filters).toMatchObject({ uncategorised: true, categoryId: null });
  });
});

describe('apply gating', () => {
  const ok = { flagsBelowCost: 0, acknowledged: false, changed: 3, expired: false, applying: false };
  it('allows a plain run', () => expect(applyBlockedReason(ok)).toBeNull());
  it('needs the acknowledgement when rows are below cost', () => {
    expect(applyBlockedReason({ ...ok, flagsBelowCost: 2 })).toContain('below-cost');
    expect(applyBlockedReason({ ...ok, flagsBelowCost: 2, acknowledged: true })).toBeNull();
  });
  it('blocks expired, empty and running runs', () => {
    expect(applyBlockedReason({ ...ok, expired: true })).toContain('expired');
    expect(applyBlockedReason({ ...ok, changed: 0 })).toContain('Nothing');
    expect(applyBlockedReason({ ...ok, applying: true })).toBe('Applying…');
  });
});

describe('countdown and runs', () => {
  const now = Date.parse('2026-12-17T10:00:00Z');
  it('formats minutes and seconds and reports expiry', () => {
    expect(countdownLabel('2026-12-17T10:12:05Z', now)).toBe('12:05');
    expect(countdownLabel('2026-12-17T09:59:59Z', now)).toBe('Expired');
  });
  it('lets a live preview continue', () => {
    expect(canContinueRun({ status: 'Previewed', expiresAt: '2026-12-17T10:05:00Z' }, now)).toBe(true);
    expect(canContinueRun({ status: 'Applied', expiresAt: '2026-12-17T10:05:00Z' }, now)).toBe(false);
    expect(canContinueRun({ status: 'Previewed', expiresAt: '2026-12-17T09:00:00Z' }, now)).toBe(false);
  });
  it('summarises a result without zero parts', () => {
    expect(resultSummary({ applied: 12, stale: 1, unchanged: 0, skipped: 0, failed: [] })).toBe('12 applied, 1 stale');
    expect(resultSummary({ applied: 0, stale: 0, unchanged: 2, skipped: 3, failed: [{}] })).toBe('0 applied, 2 unchanged, 3 skipped, 1 failed');
  });
});

describe('report range and labels', () => {
  it('counts days inclusively and hints beyond 92', () => {
    expect(rangeDays('2026-12-01', '2026-12-01')).toBe(1);
    expect(rangeHint('2026-09-16', '2026-12-17')).toContain('at most 92');
    expect(rangeHint('2026-09-17', '2026-12-17')).toBeNull();
    expect(rangeHint('2026-12-17', '2026-12-01')).toContain('before');
    expect(rangeHint('', '2026-12-01')).toBeNull();
  });
  it('labels sources and rounding', () => {
    expect(sourceLabel('ManualEarlier')).toBe('Manual (earlier)');
    expect(sourceLabel('Bulk')).toBe('Bulk');
    expect(roundingLabel('None', 'Nearest')).toBe('None');
    expect(roundingLabel('EndIn9', 'Up')).toContain('· up');
  });
});
