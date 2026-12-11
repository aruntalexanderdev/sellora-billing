using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Auth;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

public record LoginRequest(
    [Required] string UsernameOrEmail,
    [Required] string Password
);

public record RefreshRequest(
    [Required] string RefreshToken
);

public record AuthRoleDto(Guid Id, string Name, RoleScope ScopeType, Guid? BranchId);

public record AllowedBranchDto(Guid Id, string Code, string Name, bool IsPrimary, bool IsDefault);

public record UserSummaryDto(
    Guid Id,
    string FirstName,
    string LastName,
    string Username,
    string Email,
    string RoleName,
    string[] Permissions,
    Guid CompanyId,
    string CompanyName,
    CompanyAccessScope AccessScope,
    Guid? PrimaryBranchId,
    AllowedBranchDto[] AllowedBranches,
    AuthRoleDto[]? Roles = null,
    bool MustChangePassword = false
)
{
    public static UserSummaryDto From(AuthenticatedUserSummary s) =>
        new(s.Id, s.FirstName, s.LastName, s.Username, s.Email, s.RoleName, s.Permissions.ToArray(), s.CompanyId, s.CompanyName,
            s.AccessScope, s.PrimaryBranchId,
            (s.AllowedBranches ?? []).Select(b => new AllowedBranchDto(b.Id, b.Code, b.Name, b.IsPrimary, b.IsDefault)).ToArray(),
            (s.Roles ?? []).Select(r => new AuthRoleDto(r.Id, r.Name, r.ScopeType, r.BranchId)).ToArray(),
            s.MustChangePassword);
}

public record CompanyOptionDto(Guid Id, string Name);

/// <summary>GET auth/me: the user summary plus every company the user may switch to.</summary>
public record MeResponse(
    Guid Id,
    string FirstName,
    string LastName,
    string Username,
    string Email,
    string RoleName,
    string[] Permissions,
    Guid CompanyId,
    string CompanyName,
    CompanyAccessScope AccessScope,
    Guid? PrimaryBranchId,
    AllowedBranchDto[] AllowedBranches,
    CompanyOptionDto[] Companies,
    GovernanceHintDto? Governance,
    AuthRoleDto[]? Roles = null,
    // Obsolete (Phase 01): superseded by CompanyPermissions + the active-branch Permissions; kept until the SPA stops reading it.
    string[]? PermissionsAnyBranch = null,
    // Phase 01 (FI-D11): codes held company-level (Administrator = full catalogue).
    string[]? CompanyPermissions = null,
    // GS-D15: codes of the optional features enabled for the current company (CompanyFeatureCatalog), e.g. "GlobalSearch".
    string[]? EnabledFeatures = null,
    // Forgot-password BR7: an admin reset the password; the SPA keeps the user on change-password until it is cleared.
    bool MustChangePassword = false
) : UserSummaryDto(Id, FirstName, LastName, Username, Email, RoleName, Permissions, CompanyId, CompanyName, AccessScope, PrimaryBranchId, AllowedBranches, Roles, MustChangePassword);

public record SwitchCompanyRequest(
    [Required] Guid CompanyId,
    [Required] string RefreshToken
);

public record AuthResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    UserSummaryDto User
)
{
    public static AuthResponse From(AuthResult r) =>
        new(r.AccessToken, r.AccessTokenExpiresAt, r.RefreshToken, r.RefreshTokenExpiresAt, UserSummaryDto.From(r.User));
}

/// <summary>The caller's governance membership in the current company (a UI hint only — every governance endpoint re-checks
/// the database). Null when the caller is not an active governance member.</summary>
public record GovernanceHintDto(Guid MemberId, string Title, string[] Permissions);

/// <summary>Forgot-password step 1 (anonymous). The reply never says whether the account exists (BR1).</summary>
public record ForgotPasswordRequest([Required, EmailAddress, MaxLength(200)] string Email);

public record ForgotPasswordResponse(string Message);
