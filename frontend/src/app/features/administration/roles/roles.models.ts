import type { AiAssistedFieldRequest } from '../../../shared/ai/ai.models';
import type { RoleScope } from '../../../core/auth/auth.models';

export type { RoleScope };

/** Mirrors Api/Contracts/RoleContracts.cs RoleListItemDto. */
export interface RoleListItem {
  id: string;
  name: string;
  description: string | null;
  isSystem: boolean;
  isActive: boolean;
  userCount: number;
  scopeType: RoleScope;
  branchId: string | null;
  branchName: string | null;
  /** The role holds at least one branch administration code (FI-D45); only a company-path actor may change it. */
  holdsBranchAdministration: boolean;
}

/** Mirrors RoleDetailDto. */
export interface RoleDetail {
  id: string;
  name: string;
  description: string | null;
  isSystem: boolean;
  isActive: boolean;
  permissionCodes: string[];
  scopeType: RoleScope;
  branchId: string | null;
  branchName: string | null;
}

/** Mirrors CreateRoleRequest: a Branch role needs `branchId` and only branch-eligible codes. */
export interface CreateRoleRequest {
  name: string;
  description?: string | null;
  permissionCodes: string[];
  scopeType?: RoleScope;
  branchId?: string | null;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

/** Mirrors UpdateRoleRequest. Scope fields are immutable: the client never sends them on update. */
export interface UpdateRoleRequest {
  name: string;
  description?: string | null;
  permissionCodes: string[];
  aiAssistedFields?: AiAssistedFieldRequest[];
}

/** Mirrors RoleContracts.cs BranchMemberDto. */
export interface BranchMember {
  userId: string;
  membershipId: string;
  firstName: string;
  lastName: string;
  username: string;
  membershipStatus: 'Active' | 'Suspended' | 'Revoked';
  isPrimary: boolean;
}

export interface RoleListFilter {
  scope?: RoleScope;
  branchId?: string | null;
}

/** R2: a snapshot of a role in its history (camelCase AuditEvent before/after). */
export interface RoleSnapshot {
  name?: string;
  description?: string | null;
  permissions?: string[];
  isActive?: boolean;
  sourceRoleId?: string | null;
  sourceRoleName?: string | null;
}

/** R2: mirrors AuditEventDto for a role (actions role.created / updated / duplicated / deactivated / reactivated). */
export interface RoleHistoryEvent {
  id: string;
  occurredAt: string;
  actorUserId: string | null;
  actorName: string | null;
  action: string;
  before: RoleSnapshot | null;
  after: RoleSnapshot | null;
}
