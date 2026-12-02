using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Permissions;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Notification access per membership (NT-D4, BR1, NT-D54): the same queries as <see cref="EffectivePermissionService.LoadAsync"/> plus the dates
/// (membership creation, role assignment start, grant, allocation start). Cached in IMemoryCache by ("notif-access", membershipId, accessVersion), 5-minute TTL.
/// Rules (spec "Access evaluation"): company role + CompanyWide membership (or Administrator) -> wide codes; company role + AssignedBranches membership, or a
/// branch role at B with an active allocation to an active branch -> <c>p:code:b:B</c> plus <c>p:code:any</c> (branch-eligible codes only; company-only codes stay wide-only, NT-D47).
/// Announcement keys (<c>a:branch:B</c>, <c>a:role:R</c>, <c>a:role:R:b:B</c>) are added by <see cref="AnnouncementKeys"/> for every member with an active role. Earliest "since" wins for duplicate keys; ended assignments are ignored; a re-grant has a new start, so older items stay hidden.
/// </summary>
public sealed class NotificationAccessService(SelloraDbContext db, IMemoryCache cache, IMembershipContext membership) : INotificationAccessService
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public async Task<NotificationAccess> GetCurrentAsync(CancellationToken ct = default) =>
        membership.MembershipId is { } id ? await GetAsync(id, membership.AccessVersion, ct) : NotificationAccess.None;

    public async Task<NotificationAccess> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default)
    {
        var key = ("notif-access", membershipId, accessVersion);
        if (cache.TryGetValue(key, out NotificationAccess? hit) && hit is not null) return hit;

        var access = await LoadAsync(db, membershipId, ct);
        cache.Set(key, access, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = 1 });
        return access;
    }

    /// <summary>Uncached evaluation.</summary>
    public static async Task<NotificationAccess> LoadAsync(SelloraDbContext db, Guid membershipId, CancellationToken ct)
    {
        var m = await db.UserCompanyMemberships
            .Where(x => x.Id == membershipId && x.Status == MembershipStatus.Active)
            .Select(x => new { x.CompanyId, x.UserId, x.AccessScope, x.CreatedAt })
            .FirstOrDefaultAsync(ct);
        if (m is null) return NotificationAccess.None;
        var cid = m.CompanyId;

        var roles = await (
            from a in db.UserRoleAssignments
            join r in db.Roles on a.RoleId equals r.Id
            where a.CompanyId == cid && a.UserCompanyMembershipId == membershipId && a.Status == AssignmentStatus.Active
                && r.CompanyId == cid && r.IsActive
            select new { RoleId = r.Id, r.IsSystem, r.ScopeType, a.BranchId, a.StartAt })
            .ToListAsync(ct);
        var wide = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var keys = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (roles.Count == 0) return new NotificationAccess(membershipId, m.UserId, cid, wide, keys);

        // Active allocations to active branches (a branch role, or an AssignedBranches member's company role, applies only there).
        var allocations = await db.UserBranchAssignments
            .Where(a => a.CompanyId == cid && a.UserCompanyMembershipId == membershipId && a.Status == AssignmentStatus.Active)
            .Select(a => new { a.BranchId, a.StartAt })
            .ToListAsync(ct);
        var allocatedIds = allocations.Select(a => a.BranchId).Distinct().ToArray();
        var activeBranchIds = allocatedIds.Length == 0 ? [] : await db.Branches
            .Where(b => b.CompanyId == cid && b.IsActive && allocatedIds.Contains(b.Id))
            .Select(b => b.Id)
            .ToListAsync(ct);
        var allocationStart = new Dictionary<Guid, DateTimeOffset>();
        foreach (var a in allocations.Where(a => activeBranchIds.Contains(a.BranchId)))
        {
            // Duplicate rows for one branch (history): earliest wins.
            if (!allocationStart.TryGetValue(a.BranchId, out var s) || a.StartAt < s) allocationStart[a.BranchId] = a.StartAt;
        }

        var roleIds = roles.Select(r => r.RoleId).Distinct().ToArray();
        var grants = await db.RolePermissions
            .Where(rp => roleIds.Contains(rp.RoleId))
            .Select(rp => new { rp.RoleId, rp.Permission.Code, rp.GrantedAt })
            .ToListAsync(ct);
        var grantsByRole = grants.GroupBy(g => g.RoleId).ToDictionary(g => g.Key, g => g.ToList());
        var catalogue = NotificationPermissionCodes.All.ToHashSet(StringComparer.Ordinal);

        static void Put(Dictionary<string, DateTimeOffset> target, string key, DateTimeOffset since)
        {
            if (!target.TryGetValue(key, out var existing) || since < existing) target[key] = since;
        }

        foreach (var role in roles)
        {
            var baseSince = Max(m.CreatedAt, role.StartAt);
            if (role.IsSystem && role.ScopeType == RoleScope.Company)
            {
                // Administrator: every catalogue code, company-wide (EffectivePermissionSet.IsAdministrator).
                foreach (var code in catalogue) Put(wide, code, baseSince);
                continue;
            }

            var held = grantsByRole.TryGetValue(role.RoleId, out var list) ? list : [];
            if (role.ScopeType == RoleScope.Company)
            {
                foreach (var g in held.Where(g => catalogue.Contains(g.Code)))
                {
                    var since = Max(baseSince, g.GrantedAt);
                    if (m.AccessScope == CompanyAccessScope.CompanyWide)
                    {
                        Put(wide, g.Code, since);
                    }
                    else if (PermissionCatalog.IsBranchEligible(g.Code))
                    {
                        foreach (var (branchId, start) in allocationStart)
                        {
                            var s = Max(since, start);
                            Put(keys, NotificationAudienceKeys.Branch(g.Code, branchId), s);
                            Put(keys, NotificationAudienceKeys.Any(g.Code), s);
                        }
                    }
                }
            }
            else if (role.BranchId is { } roleBranch && allocationStart.TryGetValue(roleBranch, out var start))
            {
                foreach (var g in held.Where(g => catalogue.Contains(g.Code) && PermissionCatalog.IsBranchEligible(g.Code)))
                {
                    var s = Max(Max(baseSince, g.GrantedAt), start);
                    Put(keys, NotificationAudienceKeys.Branch(g.Code, roleBranch), s);
                    Put(keys, NotificationAudienceKeys.Any(g.Code), s);
                }
            }
        }

        // Announcement audiences (N3): every member with at least one active role assignment.
        var isWide = m.AccessScope == CompanyAccessScope.CompanyWide || roles.Any(r => r.IsSystem && r.ScopeType == RoleScope.Company);
        var companyBranchIds = isWide
            ? await db.Branches.Where(b => b.CompanyId == cid && b.IsActive).Select(b => b.Id).ToListAsync(ct)
            : [];
        foreach (var (key, since) in AnnouncementKeys(
            m.CreatedAt, isWide, roles.Select(r => new AnnouncementRole(r.RoleId, r.ScopeType, r.BranchId, r.StartAt)).ToList(), allocationStart, companyBranchIds))
        {
            Put(keys, key, since);
        }

        return new NotificationAccess(membershipId, m.UserId, cid, wide, keys);
    }

    /// <summary>An active role assignment as the announcement audience rules see it.</summary>
    public sealed record AnnouncementRole(Guid RoleId, RoleScope ScopeType, Guid? BranchId, DateTimeOffset StartAt);

    /// <summary>
    /// The announcement audience keys of one membership with at least one active role and at least one accessible branch (otherwise none), each with its "since" (earliest wins):
    /// <list type="bullet">
    /// <item><c>a:branch:B</c> for every branch the member can access: all active company branches for a company-wide member or Administrator (NT-D48),
    /// otherwise the actively allocated, active branches;</item>
    /// <item><c>a:role:R</c> for every active role assignment;</item>
    /// <item><c>a:role:R:b:B</c> for a branch role at B (when B is accessible) and, for a company role, for every accessible branch.</item>
    /// </list>
    /// Pure so <see cref="AnnouncementService"/> can evaluate the same rules for every membership (preview count = actual reach).
    /// </summary>
    public static Dictionary<string, DateTimeOffset> AnnouncementKeys(
        DateTimeOffset membershipCreatedAt, bool isWide, IReadOnlyList<AnnouncementRole> roles,
        IReadOnlyDictionary<Guid, DateTimeOffset> allocationStart, IReadOnlyCollection<Guid> companyBranchIds)
    {
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (roles.Count == 0) return result;

        void Put(string key, DateTimeOffset since)
        {
            if (!result.TryGetValue(key, out var existing) || since < existing) result[key] = since;
        }

        var memberSince = Max(membershipCreatedAt, roles.Min(r => r.StartAt));
        // Accessible branches with the instant access started (wide: from membership; allocated: from the allocation).
        var accessible = new Dictionary<Guid, DateTimeOffset>();
        if (isWide)
        {
            foreach (var b in companyBranchIds) accessible[b] = memberSince;
        }
        foreach (var (branchId, start) in allocationStart)
        {
            var s = Max(memberSince, start);
            if (!accessible.TryGetValue(branchId, out var existing) || s < existing) accessible[branchId] = s;
        }
        if (accessible.Count == 0) return result; // no branch access (ended allocations, inactive branches): nothing reaches this member, like the permission keys
        foreach (var (branchId, since) in accessible) Put(NotificationAudienceKeys.AnnouncementBranch(branchId), since);

        foreach (var role in roles)
        {
            var roleSince = Max(membershipCreatedAt, role.StartAt);
            Put(NotificationAudienceKeys.AnnouncementRole(role.RoleId), roleSince);
            if (role.ScopeType == RoleScope.Company)
            {
                foreach (var (branchId, since) in accessible) Put(NotificationAudienceKeys.AnnouncementRoleAtBranch(role.RoleId, branchId), Max(roleSince, since));
            }
            else if (role.BranchId is { } roleBranch && accessible.TryGetValue(roleBranch, out var since))
            {
                Put(NotificationAudienceKeys.AnnouncementRoleAtBranch(role.RoleId, roleBranch), Max(roleSince, since));
            }
        }
        return result;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
