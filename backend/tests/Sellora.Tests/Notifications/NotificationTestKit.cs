using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Permissions;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Builds users, roles, memberships and allocations on any InMemory context of the default company, and the notification services for one membership.</summary>
internal sealed class NotificationKit(SelloraDbContext db)
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 4096 });
    private Dictionary<string, Permission>? _permissions;

    public SelloraDbContext Db => db;

    private Dictionary<string, Permission> Permissions()
    {
        if (_permissions is not null) return _permissions;
        var existing = db.Permissions.AsNoTracking().ToList();
        if (existing.Count == 0)
        {
            existing = PermissionCatalog.All
                .Select(p => new Permission { Id = Guid.NewGuid(), Code = p.Code, Module = p.Module, Action = p.Action, Description = p.Description }).ToList();
            db.Permissions.AddRange(existing);
            db.SaveChanges();
            db.ChangeTracker.Clear();
        }
        return _permissions = existing.ToDictionary(p => p.Code);
    }

    public Role CompanyRole(string name, params string[] codes) => Save(Rbac.RoleWith(name, Permissions(), codes));

    public Role BranchRole(string name, Guid branchId, params string[] codes)
    {
        var role = Rbac.RoleWith(name, Permissions(), codes);
        role.ScopeType = RoleScope.Branch;
        role.BranchId = branchId;
        return Save(role);
    }

    private Role Save(Role role)
    {
        db.Roles.Add(role);
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return role;
    }

    /// <summary>A user with an Active membership, the role assignments and (for AssignedBranches) the allocations; the first allocation is primary.</summary>
    public (User User, UserCompanyMembership Membership) Member(string name, CompanyAccessScope scope, Role[] roles, params Guid[] allocated)
    {
        var user = Rbac.NewUser(name);
        var m = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = user.Id, CompanyId = TestCompany.DefaultId, Status = MembershipStatus.Active, AccessScope = scope };
        db.Users.Add(user);
        db.UserCompanyMemberships.Add(m);
        foreach (var role in roles) db.UserRoleAssignments.Add(Rbac.Assignment(m, role));
        for (var i = 0; i < allocated.Length; i++)
        {
            db.UserBranchAssignments.Add(new UserBranchAssignment
            {
                Id = Guid.NewGuid(), CompanyId = m.CompanyId, UserCompanyMembershipId = m.Id, BranchId = allocated[i], IsPrimary = i == 0,
                Status = AssignmentStatus.Active, StartAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            });
        }
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return (user, m);
    }

    public (User User, UserCompanyMembership Membership) CompanyWide(string name, params string[] codes) =>
        Member(name, CompanyAccessScope.CompanyWide, [CompanyRole($"{name}-role", codes)]);

    /// <summary>An AssignedBranches member allocated to <paramref name="branches"/> holding a branch role with <paramref name="codes"/> at each.</summary>
    public (User User, UserCompanyMembership Membership) BranchMember(string name, string[] codes, params Guid[] branches) =>
        Member(name, CompanyAccessScope.AssignedBranches, branches.Select(b => BranchRole($"{name}-{b:N}", b, codes)).ToArray(), branches);

    public static MembershipContext Context(UserCompanyMembership m, long? accessVersion = null)
    {
        var c = new MembershipContext();
        c.Set(m.Id, accessVersion ?? m.AccessVersion);
        return c;
    }

    public NotificationPublisher Publisher(UserCompanyMembership m, IBranchContext? branches = null) =>
        new(db, Context(m), branches ?? TestCompany.Branch);

    public NotificationAccessService Access(UserCompanyMembership m, long? accessVersion = null) => new(db, _cache, Context(m, accessVersion));

    public NotificationService Reader(UserCompanyMembership m, IBranchContext? branches = null, long? accessVersion = null) =>
        new(db, Access(m, accessVersion), branches ?? TestCompany.Branch);

    /// <summary>Publishes as <paramref name="actor"/> and commits (what a service does with its own SaveChanges).</summary>
    public async Task PublishAsync(UserCompanyMembership actor, NotificationEvent e)
    {
        await Publisher(actor).PublishAsync(e);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public static NotificationEvent Fyi(string[] permissions, Guid?[] branches, string type = "test.fyi", bool anyHolder = false, IReadOnlyCollection<Guid>? excluded = null,
        string category = NotificationCategories.Stock, string priority = NotificationPriorities.Info, Guid? documentId = null, string? dedupKey = null) => new()
    {
        Type = type, Category = category, Kind = NotificationKinds.Info, Priority = priority,
        RequiredPermissions = permissions, AudienceBranches = branches, AnyHolder = anyHolder, LabelBranchId = branches.FirstOrDefault(b => b.HasValue),
        Document = documentId is { } d ? new NotificationDocument(NotificationDocumentTypes.StockTransfer, d, "TR-1") : null,
        Payload = new { n = 1 }, ExcludedUserIds = excluded ?? [], DedupKey = dedupKey,
    };

    public static NotificationEvent Action(string[] permissions, Guid?[] branches, Guid subjectId, string actionType = NotificationActionTypes.TransferApprove,
        string type = "test.action", Guid? documentId = null) => new()
    {
        Type = type, Category = NotificationCategories.Stock, Kind = NotificationKinds.Action, Priority = NotificationPriorities.Action,
        RequiredPermissions = permissions, AudienceBranches = branches, LabelBranchId = branches.FirstOrDefault(b => b.HasValue),
        Document = new NotificationDocument(NotificationDocumentTypes.StockTransfer, documentId ?? subjectId, "TR-1"),
        SubjectType = NotificationDocumentTypes.StockTransfer, SubjectId = subjectId, ActionType = actionType, Payload = new { n = 1 },
    };
}
