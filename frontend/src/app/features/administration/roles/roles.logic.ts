import type { PermissionCatalogEntry } from '../permissions/permissions.models';
import type { CreateRoleRequest, RoleHistoryEvent, RoleScope, UpdateRoleRequest } from './roles.models';

/**
 * Mirror of backend PermissionCatalog.BranchEligibleCodes (Phase 7 D5). Fallback only: used when a GET /permissions entry carries no
 * `scope` (the server `scope` is preferred); the server stays authoritative (it rejects any other code on a branch role).
 */
export const BRANCH_ELIGIBLE_CODES: ReadonlySet<string> = new Set([
  'Sales.View', 'Sales.Create', 'Sales.PriceOverride', 'Sales.BillDiscount', 'Sales.Edit', 'Sales.Receive', 'Sales.Return', 'Sales.Refund', 'Sales.Cancel',
  'Offers.View', 'Offers.Manage',
  'Purchase.View', 'Purchase.Create', 'Purchase.Edit', 'Purchase.Pay', 'Purchase.Return', 'Purchase.Refund', 'Purchase.Cancel',
  'Inventory.Adjust', 'StockLocations.View', 'Inventory.View',
  'StockTransfers.View', 'StockTransfers.Create', 'StockTransfers.Approve', 'StockTransfers.Dispatch', 'StockTransfers.Receive', 'StockTransfers.Cancel', 'Shipments.View', 'Shipments.Plan', 'Shipments.Load',
  'Expenses.View', 'Expenses.Create', 'Expenses.Edit', 'Expenses.Cancel',
  'Customers.View',
  'Reports.Sales', 'Reports.Purchase', 'Reports.Stock', 'Reports.Movement',
  'Branch.Roles.View', 'Branch.Roles.Manage', 'Branch.Users.AssignRoles',
  'Branch.Users.View', 'Branch.Users.Create', 'Branch.Users.Edit', 'Branch.Users.Disable', 'Branch.Users.ResetPassword',
]);

/**
 * Branch administration codes (FI-D45): only the company path may put them in a role. Branch-path actors (Roles.Create-less) must not
 * be offered them; the server rejects them regardless.
 */
export const BRANCH_ADMIN_CODES: ReadonlySet<string> = new Set([
  'Branch.Users.View', 'Branch.Users.Create', 'Branch.Users.Edit', 'Branch.Users.Disable', 'Branch.Users.ResetPassword',
  'Branch.Roles.View', 'Branch.Roles.Manage', 'Branch.Users.AssignRoles',
]);

/** True when any of the codes is a branch administration code. */
export function holdsBranchAdminCode(codes: Iterable<string>): boolean {
  for (const c of codes) if (BRANCH_ADMIN_CODES.has(c)) return true;
  return false;
}

export function isBranchAdminCode(code: string): boolean {
  return BRANCH_ADMIN_CODES.has(code);
}

/** Catalogue without branch administration codes (used when the actor is on the branch path). */
export function withoutBranchAdminCodes(catalog: PermissionCatalogEntry[]): PermissionCatalogEntry[] {
  return catalog.filter((e) => !isBranchAdminCode(e.code));
}

export function isBranchEligible(entry: Pick<PermissionCatalogEntry, 'code' | 'scope'>): boolean {
  return entry.scope ? entry.scope === 'CompanyOrBranch' : BRANCH_ELIGIBLE_CODES.has(entry.code);
}

/** The catalogue a role of `scope` may pick from: everything for Company, only branch-eligible codes for Branch. */
export function eligibleCatalog(catalog: PermissionCatalogEntry[], scope: RoleScope): PermissionCatalogEntry[] {
  return scope === 'Branch' ? catalog.filter(isBranchEligible) : catalog;
}

/** Drops selected codes that the scope does not allow (when switching a new role to Branch). */
export function pruneSelection(selected: ReadonlySet<string>, catalog: PermissionCatalogEntry[], scope: RoleScope): Set<string> {
  const allowed = new Set(eligibleCatalog(catalog, scope).map((e) => e.code));
  return new Set([...selected].filter((c) => allowed.has(c)));
}

/** Create sends scope + branch; update never does (scope is immutable, the server rejects a change). */
export function buildCreateRoleRequest(
  v: { name: string; description: string; scopeType: RoleScope; branchId: string }, codes: Iterable<string>,
): CreateRoleRequest {
  return {
    name: v.name.trim(),
    description: v.description.trim() || null,
    permissionCodes: [...codes],
    scopeType: v.scopeType,
    branchId: v.scopeType === 'Branch' ? v.branchId : null,
  };
}

export function buildUpdateRoleRequest(v: { name: string; description: string }, codes: Iterable<string>): UpdateRoleRequest {
  return { name: v.name.trim(), description: v.description.trim() || null, permissionCodes: [...codes] };
}

/** Scope label for lists: "Company" or the branch name. */
export function scopeLabel(r: { scopeType: RoleScope; branchName: string | null }): string {
  return r.scopeType === 'Branch' ? `Branch${r.branchName ? ` · ${r.branchName}` : ''}` : 'Company';
}

/**
 * UI mirror of RoleRules.CanManageAsync (server stays authoritative): company roles need the company-level `Roles.*` code,
 * branch roles need that code or Branch.Roles.Manage.
 */
export function canManageRole(
  has: (code: string) => boolean, scope: RoleScope, companyCode: string, holdsBranchAdministration = false,
): boolean {
  if (has(companyCode)) return true;
  // FI-D45: a role holding branch administration codes is changed by the company path only (server: branch_administration_company_only).
  return scope === 'Branch' && !holdsBranchAdministration && has('Branch.Roles.Manage');
}

/** R2: one line of the role History tab: what happened and, for an edit, what changed. */
export interface RoleHistoryLine {
  title: string;
  details: string[];
}

export function describeRoleEvent(e: Pick<RoleHistoryEvent, 'action' | 'before' | 'after'>): RoleHistoryLine {
  const after = e.after ?? {};
  const before = e.before ?? {};
  switch (e.action) {
    case 'role.created':
      return { title: 'Created', details: [`${after.permissions?.length ?? 0} permission(s)`] };
    case 'role.duplicated':
      return { title: `Created as a copy of ${after.sourceRoleName ?? 'another role'}`, details: [`${after.permissions?.length ?? 0} permission(s)`] };
    case 'role.deactivated':
      return { title: 'Deactivated', details: [] };
    case 'role.reactivated':
      return { title: 'Reactivated', details: [] };
    case 'role.updated': {
      const details: string[] = [];
      if (before.name !== after.name) details.push(`Name: ${before.name ?? '—'} → ${after.name ?? '—'}`);
      if ((before.description ?? null) !== (after.description ?? null)) details.push('Description changed');
      const was = new Set(before.permissions ?? []);
      const now = new Set(after.permissions ?? []);
      const added = [...now].filter((c) => !was.has(c));
      const removed = [...was].filter((c) => !now.has(c));
      if (added.length) details.push(`Added: ${added.join(', ')}`);
      if (removed.length) details.push(`Removed: ${removed.join(', ')}`);
      return { title: 'Edited', details };
    }
    default:
      return { title: e.action, details: [] };
  }
}
