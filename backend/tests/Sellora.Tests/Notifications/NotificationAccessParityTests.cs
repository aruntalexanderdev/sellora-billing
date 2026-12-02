using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Permissions;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>
/// NT-D55 / DQ9: <see cref="NotificationAccessService"/> duplicates the rules of <see cref="EffectivePermissionService"/> (it adds dates). For every
/// catalogue code and branch the notification visibility must equal <see cref="EffectivePermissionSet.HasAtBranch"/> intersected with the member's branch
/// access. The one documented difference (NT-D47): company-only codes held through a company role by an AssignedBranches member reach wide holders only.
/// </summary>
public class NotificationAccessParityTests
{
    private static readonly string[] Roles1 = ["StockTransfers.Approve", "Purchase.View", "Shipments.Plan"];
    private static readonly string[] Roles2 = ["StockTransfers.Approve", "Inventory.Price", "Tax.View", "Sales.View", "StockTransfers.Resolve"];

    private sealed record Scenario(string Name, Func<NotificationKit, RbacWorld, (User, UserCompanyMembership)> Build);

    public static IEnumerable<object[]> Scenarios()
    {
        yield return ["company-wide company role", new Scenario("cw", (k, w) => k.CompanyWide("cw", Roles1))];
        yield return ["company-wide company role incl. company-only codes", new Scenario("cwo", (k, w) => k.CompanyWide("cwo", Roles2))];
        yield return ["assigned-branches member with a company role", new Scenario("ab", (k, w) =>
            k.Member("ab", CompanyAccessScope.AssignedBranches, [k.CompanyRole("ab-role", Roles1.Concat(Roles2).Distinct().ToArray())], w.B1.Id))];
        yield return ["branch role at one of two allocated branches", new Scenario("br", (k, w) =>
            k.Member("br", CompanyAccessScope.AssignedBranches, [k.BranchRole("br-b1", w.B1.Id, Roles1.Concat(Roles2).Distinct().ToArray())], w.B1.Id, w.B2.Id))];
        yield return ["branch roles with different codes per branch", new Scenario("br2", (k, w) =>
            k.Member("br2", CompanyAccessScope.AssignedBranches,
                [k.BranchRole("r1", w.B1.Id, "StockTransfers.Approve", "Purchase.View"), k.BranchRole("r2", w.B2.Id, "Sales.View", "Purchase.Pay")], w.B1.Id, w.B2.Id))];
        yield return ["administrator", new Scenario("adm", (k, w) => k.Member("adm", CompanyAccessScope.CompanyWide, [w.Administrator]))];
        yield return ["company-wide with an extra branch role", new Scenario("mix", (k, w) =>
            k.Member("mix", CompanyAccessScope.CompanyWide, [k.CompanyRole("mix-c", "Purchase.View"), k.BranchRole("mix-b", w.B1.Id, "StockTransfers.Approve")], w.B1.Id))];
        yield return ["no roles", new Scenario("none", (k, w) => k.Member("none", CompanyAccessScope.CompanyWide, []))];
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Access_MatchesEffectivePermissionSet_ForEveryCodeAndBranch(string description, object scenario)
    {
        _ = description;
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, membership) = ((Scenario)scenario).Build(kit, w);
        await Task.Delay(10);
        w.Db.ChangeTracker.Clear();

        var set = await EffectivePermissionService.LoadAsync(w.Db, membership.Id, default);
        var access = await NotificationAccessService.LoadAsync(w.Db, membership.Id, default);
        var m = await w.Db.UserCompanyMemberships.FindAsync(membership.Id);
        var isWide = set.IsAdministrator || m!.AccessScope == CompanyAccessScope.CompanyWide;
        var allocated = w.Db.UserBranchAssignments.Where(a => a.UserCompanyMembershipId == membership.Id && a.Status == AssignmentStatus.Active).Select(a => a.BranchId).ToHashSet();
        var after = DateTimeOffset.UtcNow.AddMinutes(1);

        foreach (var code in NotificationPermissionCodes.All)
        {
            foreach (var branch in new[] { w.B1.Id, w.B2.Id, DefaultTenantBranch() })
            {
                // A company-wide member (or the Administrator) reaches every branch; an AssignedBranches member only its allocation, and
                // company-only codes (NT-D47) only through the wide path.
                var expected = set.HasAtBranch(code, branch) && (isWide || (allocated.Contains(branch) && PermissionCatalog.IsBranchEligible(code)));
                Assert.True(expected == access.Sees([code], branch, after), $"{description}: {code} at {branch}: expected {expected}");
            }

            // The company-level endpoint (null branch) reaches wide holders of the code only.
            Assert.True((isWide && set.HasCompanyLevel(code)) == access.Sees([code], null, after), $"{description}: {code} at company level");
            // A master event (any holder) reaches whoever holds the code anywhere (branch-eligible) or company-wide.
            var holdsAnywhere = (isWide && set.HasCompanyLevel(code)) || (PermissionCatalog.IsBranchEligible(code) && allocated.Any(b => set.HasAtBranch(code, b)));
            Assert.True(holdsAnywhere == access.Sees([code], null, after, anyHolder: true), $"{description}: {code} any holder");
        }
    }

    [Fact]
    public async Task Access_AssignmentStartedLater_OnlyMatchesItemsPublishedAfterIt()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, membership) = kit.BranchMember("late", ["StockTransfers.Approve"], w.B1.Id);

        var access = await NotificationAccessService.LoadAsync(w.Db, membership.Id, default);

        Assert.False(access.Sees(["StockTransfers.Approve"], w.B1.Id, DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.True(access.Sees(["StockTransfers.Approve"], w.B1.Id, DateTimeOffset.UtcNow.AddMinutes(1)));
    }

    [Fact]
    public async Task Access_EndedAllocationOrInactiveBranch_GrantsNothing()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, ended) = kit.BranchMember("ended", ["StockTransfers.Approve"], w.B1.Id);
        var (_, inactive) = kit.BranchMember("inactive", ["StockTransfers.Approve"], w.B2.Id);
        var allocation = w.Db.UserBranchAssignments.Single(a => a.UserCompanyMembershipId == ended.Id);
        allocation.Status = AssignmentStatus.Ended;
        allocation.EndAt = DateTimeOffset.UtcNow;
        w.Db.Branches.Single(b => b.Id == w.B2.Id).IsActive = false;
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();

        Assert.True((await NotificationAccessService.LoadAsync(w.Db, ended.Id, default)).IsEmpty);
        Assert.True((await NotificationAccessService.LoadAsync(w.Db, inactive.Id, default)).IsEmpty);
    }

    private static Guid DefaultTenantBranch() => TestCompany.MainBranchId;
}
