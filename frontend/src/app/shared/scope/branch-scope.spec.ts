import { isBranchWise, scopeLabel } from './branch-scope';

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
