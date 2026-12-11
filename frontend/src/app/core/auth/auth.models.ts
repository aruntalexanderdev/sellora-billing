export type CompanyAccessScope = 'CompanyWide' | 'AssignedBranches';
export type RoleScope = 'Company' | 'Branch';

/** Mirrors Api/Contracts/AuthContracts.cs AllowedBranchDto. */
export interface AllowedBranch {
  id: string;
  code: string;
  name: string;
  isPrimary: boolean;
  isDefault: boolean;
}

/** Mirrors AuthRoleDto. */
export interface AuthRole {
  id: string;
  name: string;
  scopeType: RoleScope;
  branchId: string | null;
}

/** Mirrors CompanyOptionDto. */
export interface CompanyOption {
  id: string;
  name: string;
}

/** Mirrors GovernanceHintDto (a UI hint only; the server re-checks). */
export interface GovernanceHint {
  memberId: string;
  title: string;
  permissions: string[];
}

/** Mirrors UserSummaryDto (login / refresh / switch-company). `permissions` here are primary-branch permissions; the ContextService (GET /auth/me) is authoritative. */
export interface AuthenticatedUser {
  id: string;
  firstName: string;
  lastName: string;
  username: string;
  email: string;
  roleName: string;
  permissions: string[];
  companyId: string;
  companyName: string;
  accessScope: CompanyAccessScope;
  primaryBranchId: string | null;
  allowedBranches: AllowedBranch[];
  roles?: AuthRole[] | null;
  /** Forgot-password BR7: an admin reset the password; only change-password works until it is changed. Absent on older servers = false. */
  mustChangePassword?: boolean;
}

/** Mirrors MeResponse: UserSummaryDto + companies + governance; permissions are those at the working branch. */
export interface MeResponse extends AuthenticatedUser {
  /** FI-D11: codes held company-level; gates the "Company view" (`scope=company`). Absent on older servers. */
  companyPermissions?: string[];
  /** BR15: optional per-company features switched on by a platform admin (e.g. 'GlobalSearch'). Absent on older servers = none. */
  enabledFeatures?: string[];
  companies: CompanyOption[];
  governance: GovernanceHint | null;
}

export interface AuthResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
  user: AuthenticatedUser;
}

export interface LoginRequest {
  usernameOrEmail: string;
  password: string;
}

export interface SwitchCompanyRequest {
  companyId: string;
  refreshToken: string;
}

export interface ApiProblem {
  title?: string;
  detail?: string;
  status?: number;
  code?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
}
