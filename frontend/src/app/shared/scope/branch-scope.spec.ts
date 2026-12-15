import { isBranchWise, scopeLabel, isSplit, sectionReport } from './branch-scope';
import type { BranchSplitReport } from './branch-scope';

describe('branch scope (R1, D2)', () => {
  it('labels branch, company-level and total rows', () => {
    expect(scopeLabel({ scopeGroup: 'Branch', branchCode: 'BLR', branchName: 'Bengaluru' })).toBe('BLR');
    expect(scopeLabel({ scopeGroup: 'Branch', branchCode: null, branchName: 'Bengaluru' })).toBe('Bengaluru');
    expect(scopeLabel({ scopeGroup: 'Company' })).toBe('Company locations');
    expect(scopeLabel({ scopeGroup: 'Total' })).toBe('All branches');
  });

  it('has no label outside the Company view', () => {
    expect(scopeLabel({})).toBeNull();
    expect(scopeLabel({ scopeGroup: null })).toBeNull();
  });

  it('is branch-wise only when a row carries a scope group', () => {
    expect(isBranchWise([{}, { scopeGroup: null }])).toBe(false);
    expect(isBranchWise([{}, { scopeGroup: 'Branch' }])).toBe(true);
  });
});

describe('R1b per-branch reports', () => {
  interface Fig extends BranchSplitReport<Fig> { net: number }
  const split: Fig = {
    net: 0,
    includesTotal: false,
    branches: [
      { branchId: 'b1', branchCode: 'BLR', branchName: 'Bengaluru', report: { net: 30 } },
      { branchId: 'b2', branchCode: 'MAIN', branchName: 'Main', report: { net: 100 } },
    ],
  };

  it('isSplit only when the report has no combined total and has branch sections', () => {
    expect(isSplit(split)).toBe(true);
    expect(isSplit({ net: 130, includesTotal: true } as Fig)).toBe(false);
    expect(isSplit({ net: 0, includesTotal: false, branches: [] } as Fig)).toBe(false);
    expect(isSplit(null)).toBe(false);
  });

  it('sectionReport shows the selected branch, the first by default, and never a combined figure', () => {
    expect(sectionReport(split, null)!.net).toBe(30);
    expect(sectionReport(split, 'b2')!.net).toBe(100);
    expect(sectionReport(split, 'unknown')!.net).toBe(30);
    const whole: Fig = { net: 130, includesTotal: true };
    expect(sectionReport(whole, 'b1')).toBe(whole);
  });
});
