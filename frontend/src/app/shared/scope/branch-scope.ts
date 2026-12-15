/**
 * R1 (D2): in the Company view, stock and profit reads are branch-wise. Each row of a stock read carries the branch it belongs to, or
 * marks the company-level locations / the all-branch total (the total only for users who work in every branch).
 */
export type ScopeGroup = 'Branch' | 'Company' | 'Total';

export interface BranchScopedRow {
  branchId?: string | null;
  branchCode?: string | null;
  branchName?: string | null;
  scopeGroup?: ScopeGroup | null;
}

/** The Branch cell of a Company view row; null outside the Company view (the row is the active branch). */
export function scopeLabel(row: BranchScopedRow): string | null {
  switch (row.scopeGroup) {
    case 'Branch':
      return row.branchCode ?? row.branchName ?? 'Branch';
    case 'Company':
      return 'Company locations';
    case 'Total':
      return 'All branches';
    default:
      return null;
  }
}

/** True when any row is branch-wise, i.e. the page shows a Branch column. */
export function isBranchWise(rows: readonly BranchScopedRow[]): boolean {
  return rows.some((r) => !!r.scopeGroup);
}
