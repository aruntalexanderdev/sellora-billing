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

/**
 * R1b: in the Company view a user limited to some branches gets accounts reports per branch: the top-level figures are zero
 * (`includesTotal: false`) and `branches` holds the same report for each branch. Everyone else gets `includesTotal` true and no branches.
 */
export interface BranchSection<T> {
  branchId: string;
  branchCode: string | null;
  branchName: string | null;
  report: T;
}

export interface BranchSplitReport<T> {
  branches?: BranchSection<T>[] | null;
  includesTotal?: boolean;
}

/** True when the report is per branch (no combined figure). */
export function isSplit<T>(report: BranchSplitReport<T> | null | undefined): boolean {
  return !!report && report.includesTotal === false && !!report.branches?.length;
}

/** The figures to show: the selected branch's report (first by default) when the report is per branch, else the report itself. */
export function sectionReport<T extends BranchSplitReport<T>>(report: T | null, branchId: string | null): T | null {
  if (!report || !isSplit(report)) return report;
  const branches = report.branches!;
  return (branches.find((b) => b.branchId === branchId) ?? branches[0]).report;
}

export function sectionLabel(s: Pick<BranchSection<unknown>, 'branchCode' | 'branchName'>): string {
  return s.branchCode ?? s.branchName ?? 'Branch';
}
