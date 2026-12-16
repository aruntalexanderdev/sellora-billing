using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Auth;
using Sellora.Domain.Entities;
using Sellora.Domain.Permissions;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Api;

/// <summary>
/// Phase H privilege-escalation rules for user and role management (arch §7.6), run against
/// <see cref="UsersController"/> / <see cref="RolesController"/> on EF InMemory:
/// H1 only Administrators assign the Administrator role or touch Administrator accounts; H2 nobody changes their own
/// role (so the last active Administrator cannot be removed); H3 nobody grants a permission they do not hold
/// (create, edit, duplicate); H4 a role with active users cannot be deactivated and an inactive role grants nothing.
/// </summary>
public class AccessManagementRulesTests
{
    private const string ValidPassword = "Str0ng!Passw0rd";

    private sealed class FakeHasher : IPasswordHasher
    {
        public string Hash(string password) => "hash:" + password;
        public bool Verify(string password, string hash) => hash == "hash:" + password;
    }

    private sealed record Fixture(SelloraDbContext Db, Role Admin, Role Manager, Role Cashier, User AdminUser, User ManagerUser, User CashierUser);

    /// <summary>Administrator (system), User Manager (user/role admin + sales view) and Cashier (sales) roles, one user each.</summary>
    private static async Task<Fixture> SeedAsync()
    {
        var db = TestDb.NewInMemory();
        var permissions = PermissionCatalog.All
            .Select(p => new Permission { Id = Guid.NewGuid(), Code = p.Code, Module = p.Module, Action = p.Action, Description = p.Description })
            .ToDictionary(p => p.Code);
        db.Permissions.AddRange(permissions.Values);

        var admin = new Role { Id = Guid.NewGuid(), Name = "Administrator", IsSystem = true };
        var manager = RoleWith("User Manager", permissions,
            "Users.View", "Users.Create", "Users.Edit", "Users.Disable", "Users.ResetPassword",
            "Roles.View", "Roles.Create", "Roles.Edit", "Roles.Duplicate", "Roles.Disable", "Sales.View", "Company.Users.AssignRoles");
        var cashier = RoleWith("Cashier", permissions, "Sales.View", "Sales.Create");

        var adminUser = UserIn("admin");
        var managerUser = UserIn("manager");
        var cashierUser = UserIn("cashier");
        db.AddRange(admin, manager, cashier);
        Rbac.Join(db, adminUser, admin);
        Rbac.Join(db, managerUser, manager);
        Rbac.Join(db, cashierUser, cashier);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new Fixture(db, admin, manager, cashier, adminUser, managerUser, cashierUser);
    }

    private static Role RoleWith(string name, IReadOnlyDictionary<string, Permission> permissions, params string[] codes) =>
        Rbac.RoleWith(name, permissions, codes);

    private static User UserIn(string username) => Rbac.NewUser(username);

    private static ControllerContext As(User actor) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString())], "test")),
        },
    };

    private static UsersController Users(Fixture f, User actor)
    {
        f.Db.ChangeTracker.Clear();
        var access = new Sellora.Infrastructure.Services.UserAccessService(f.Db);
        return new UsersController(f.Db, new FakeHasher(), access, new Sellora.Infrastructure.Services.RoleAssignmentService(f.Db, access),
            Rbac.Effective(f.Db, Rbac.ContextOf(f.Db, actor.Id)), new Sellora.Infrastructure.Services.NotificationPublisher(f.Db, new MembershipContext(), new BranchContext())) { ControllerContext = As(actor) };
    }

    private static RolesController Roles(Fixture f, User actor)
    {
        f.Db.ChangeTracker.Clear();
        var membership = Rbac.ContextOf(f.Db, actor.Id);
        return new RolesController(f.Db, new Sellora.Infrastructure.Services.RoleService(f.Db), Rbac.Effective(f.Db, membership), membership) { ControllerContext = As(actor) };
    }

    private static CreateUserRequest NewUser(Guid roleId) =>
        new("Anu", "Varghese", "anu", "anu@selloramart.in", null, ValidPassword, ValidPassword, roleId);

    private static UpdateUserRequest Edit(User user, Guid roleId) =>
        new(user.FirstName, user.LastName, user.Username, user.Email, null, roleId);

    private static string FieldError(IActionResult? result, string field)
    {
        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>(result).Value);
        return Assert.Single(problem.Errors[field]);
    }

    private static string Title(IActionResult? result, int status)
    {
        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(status, obj.StatusCode);
        return Assert.IsType<ProblemDetails>(obj.Value).Title!;
    }

    private static string ForbiddenCode(IActionResult? result, int status = 403)
    {
        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(status, obj.StatusCode);
        return (string)Assert.IsType<ProblemDetails>(obj.Value).Extensions["code"]!;
    }

    private static async Task SetRoleActiveDirectlyAsync(Fixture f, Role role, bool active)
    {
        var tracked = await f.Db.Roles.SingleAsync(r => r.Id == role.Id);
        tracked.IsActive = active;
        await f.Db.SaveChangesAsync();
    }

    // ---- H1: Administrator role and accounts ----

    [Fact]
    public async Task CreateUser_NonAdministratorAssigningAdministratorRole_IsRejectedOnRoleId()
    {
        var f = await SeedAsync();

        var result = await Users(f, f.ManagerUser).Create(NewUser(f.Admin.Id), default);

        // Phase 7: refused as 403 administrator_assignment_forbidden (was a 400 field error on RoleId).
        Assert.Equal("Only Administrators can assign or end the Administrator role.", Title(result.Result, 403));
        Assert.Equal("administrator_assignment_forbidden", ForbiddenCode(result.Result));
        Assert.False(await f.Db.Users.AnyAsync(u => u.Username == "anu"));
    }

    [Fact]
    public async Task CreateUser_AdministratorAssigningAdministratorRole_Succeeds()
    {
        var f = await SeedAsync();

        var result = await Users(f, f.AdminUser).Create(NewUser(f.Admin.Id), default);

        Assert.IsType<CreatedAtActionResult>(result.Result);
        var anu = await f.Db.Users.SingleAsync(u => u.Username == "anu");
        Assert.Equal([f.Admin.Id], await Rbac.ActiveRoleIdsAsync(f.Db, anu.Id));
    }

    [Fact]
    public async Task UpdateUser_NonAdministratorPromotingSomeoneToAdministrator_IsRejected()
    {
        var f = await SeedAsync();

        var result = await Users(f, f.ManagerUser).Update(f.CashierUser.Id, Edit(f.CashierUser, f.Admin.Id), default);

        Assert.Equal("administrator_assignment_forbidden", ForbiddenCode(result.Result));
        Assert.Equal([f.Cashier.Id], await Rbac.ActiveRoleIdsAsync(f.Db, f.CashierUser.Id));
    }

    [Fact]
    public async Task NonAdministrator_CannotEditDisableOrResetAnAdministratorAccount()
    {
        var f = await SeedAsync();
        const string forbidden = "Only Administrators can change Administrator accounts.";

        var edit = await Users(f, f.ManagerUser).Update(f.AdminUser.Id, Edit(f.AdminUser, f.Admin.Id) with { Email = "taken@evil.test" }, default);
        var disable = await Users(f, f.ManagerUser).SetStatus(f.AdminUser.Id, new SetUserStatusRequest(UserStatus.Disabled), default);
        var reset = await Users(f, f.ManagerUser).ResetPassword(f.AdminUser.Id, default);

        Assert.Equal(forbidden, Title(edit.Result, 403));
        Assert.Equal(forbidden, Title(disable, 403));
        Assert.Equal(forbidden, Title(reset.Result, 403));
        var admin = await f.Db.Users.AsNoTracking().SingleAsync(u => u.Id == f.AdminUser.Id);
        Assert.Equal((UserStatus.Active, "admin@selloramart.in", "x"), (admin.Status, admin.Email, admin.PasswordHash));
    }

    [Fact]
    public async Task Administrator_CanManageAnotherAdministratorAccount()
    {
        var f = await SeedAsync();
        var second = UserIn("admin2");
        Rbac.Join(f.Db, second, f.Admin);
        await f.Db.SaveChangesAsync();

        var disable = await Users(f, f.AdminUser).SetStatus(second.Id, new SetUserStatusRequest(UserStatus.Disabled), default);
        var demote = await Users(f, f.AdminUser).Update(second.Id, Edit(second, f.Cashier.Id), default);

        Assert.IsType<NoContentResult>(disable);
        Assert.IsType<OkObjectResult>(demote.Result);
    }

    [Fact]
    public async Task NonAdministrator_CanStillManageOrdinaryUsers()
    {
        var f = await SeedAsync();

        var reset = await Users(f, f.ManagerUser).ResetPassword(f.CashierUser.Id, default);
        var disable = await Users(f, f.ManagerUser).SetStatus(f.CashierUser.Id, new SetUserStatusRequest(UserStatus.Disabled), default);

        Assert.IsType<OkObjectResult>(reset.Result);
        Assert.IsType<NoContentResult>(disable);
        // Forgot-password BR7: the temporary password only allows changing it.
        Assert.True((await f.Db.Users.AsNoTracking().SingleAsync(u => u.Id == f.CashierUser.Id)).MustChangePassword);
    }

    [Fact]
    public async Task AssigningARoleWithPermissionsTheCallerDoesNotHold_IsRejected_OnCreateAndUpdate()
    {
        var f = await SeedAsync();
        // Cashier holds Sales.Create, which the User Manager does not: assigning it would grant that to the new account.
        var create = await Users(f, f.ManagerUser).Create(NewUser(f.Cashier.Id), default);
        f.Db.ChangeTracker.Clear(); // a refused request is rolled back in production (scope disposed); InMemory has no transaction, so drop what it staged
        var target = UserIn("colleague");
        Rbac.Join(f.Db, target, f.Manager);
        await f.Db.SaveChangesAsync();
        var update = await Users(f, f.ManagerUser).Update(target.Id, Edit(target, f.Cashier.Id), default);

        // Phase 7: 403 role_escalation_forbidden (was a 400 field error on RoleId).
        const string expected = "You can only assign a role whose permissions you hold yourself. Not held: Sales.Create.";
        Assert.Equal(expected, Title(create.Result, 403));
        Assert.Equal(expected, Title(update.Result, 403));
        Assert.Equal("role_escalation_forbidden", ForbiddenCode(create.Result));
        Assert.Equal("role_escalation_forbidden", ForbiddenCode(update.Result));
        Assert.False(await f.Db.Users.AnyAsync(u => u.Username == "anu"));
    }

    [Fact]
    public async Task AssigningARoleWithinTheCallersPermissions_Succeeds()
    {
        var f = await SeedAsync();
        var viewer = new Role { Id = Guid.NewGuid(), Name = "Viewer" };
        viewer.RolePermissions.Add(new RolePermission { RoleId = viewer.Id, PermissionId = (await f.Db.Permissions.SingleAsync(p => p.Code == "Sales.View")).Id });
        f.Db.Roles.Add(viewer);
        await f.Db.SaveChangesAsync();

        var result = await Users(f, f.ManagerUser).Create(NewUser(viewer.Id), default);

        Assert.IsType<CreatedAtActionResult>(result.Result);
    }

    [Fact]
    public async Task DisabledCaller_HoldsNothing_EvenAsAnAdministratorWithAStillValidToken()
    {
        var f = await SeedAsync();
        var second = UserIn("admin2");
        second.Status = UserStatus.Disabled;
        Rbac.Join(f.Db, second, f.Admin);
        await f.Db.SaveChangesAsync();

        var demote = await Users(f, second).Update(f.AdminUser.Id, Edit(f.AdminUser, f.Cashier.Id), default);
        var role = await Roles(f, second).Create(new CreateRoleRequest("Viewer", null, ["Sales.View"]), default);

        Assert.Equal("Only Administrators can change Administrator accounts.", Title(demote.Result, 403));
        Assert.Equal("role_management_forbidden", ForbiddenCode(role.Result)); // holds nothing: refused before any code check
    }

    [Fact]
    public async Task UserWhoAlsoBelongsToAnotherCompany_CannotBeEditedDisabledOrReset_FromThisCompany()
    {
        var f = await SeedAsync();
        f.Db.UserCompanyMemberships.Add(TestCompany.MembershipFor(f.CashierUser, TestCompany.OtherId));
        await f.Db.SaveChangesAsync();
        const string shared = "This user also belongs to another company and cannot be changed from here.";

        var edit = await Users(f, f.AdminUser).Update(f.CashierUser.Id, Edit(f.CashierUser, f.Cashier.Id) with { Email = "x@evil.test" }, default);
        var disable = await Users(f, f.AdminUser).SetStatus(f.CashierUser.Id, new SetUserStatusRequest(UserStatus.Disabled), default);
        var reset = await Users(f, f.AdminUser).ResetPassword(f.CashierUser.Id, default);

        Assert.Equal(shared, Title(edit.Result, 403));
        Assert.Equal(shared, Title(disable, 403));
        Assert.Equal(shared, Title(reset.Result, 403));
        var cashier = await f.Db.Users.AsNoTracking().SingleAsync(u => u.Id == f.CashierUser.Id);
        Assert.Equal((UserStatus.Active, "cashier@selloramart.in", "x"), (cashier.Status, cashier.Email, cashier.PasswordHash));
    }

    // ---- H2: own role / last Administrator ----

    [Fact]
    public async Task UpdateUser_ChangingOwnRole_IsRejected()
    {
        var f = await SeedAsync();

        var result = await Users(f, f.ManagerUser).Update(f.ManagerUser.Id, Edit(f.ManagerUser, f.Cashier.Id), default);

        Assert.Equal("You cannot change your own role.", FieldError(result.Result, "RoleId"));
    }

    [Fact]
    public async Task UpdateUser_EditingOwnDetailsWithoutRoleChange_Succeeds()
    {
        var f = await SeedAsync();

        var result = await Users(f, f.ManagerUser).Update(f.ManagerUser.Id, Edit(f.ManagerUser, f.Manager.Id) with { FirstName = "Renamed" }, default);

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Fact]
    public async Task SoleAdministrator_CannotDemoteOrDisableThemselves()
    {
        var f = await SeedAsync();

        var demote = await Users(f, f.AdminUser).Update(f.AdminUser.Id, Edit(f.AdminUser, f.Cashier.Id), default);
        var disable = await Users(f, f.AdminUser).SetStatus(f.AdminUser.Id, new SetUserStatusRequest(UserStatus.Disabled), default);

        Assert.Equal("You cannot change your own role.", FieldError(demote.Result, "RoleId"));
        Assert.Equal("You cannot disable your own account.", Title(disable, 400));
        var admin = await f.Db.Users.AsNoTracking().SingleAsync(u => u.Id == f.AdminUser.Id);
        Assert.Equal(UserStatus.Active, admin.Status);
        Assert.Equal([f.Admin.Id], await Rbac.ActiveRoleIdsAsync(f.Db, f.AdminUser.Id));
    }

    // ---- Inactive roles cannot be assigned ----

    [Fact]
    public async Task AssigningAnInactiveRole_IsRejected_ButKeepingAnUnchangedInactiveRoleIsAllowed()
    {
        var f = await SeedAsync();
        var legacy = new Role { Id = Guid.NewGuid(), Name = "Legacy", IsActive = false };
        var legacyUser = UserIn("legacy");
        f.Db.Add(legacy);
        Rbac.Join(f.Db, legacyUser, legacy);
        await f.Db.SaveChangesAsync();

        var assign = await Users(f, f.AdminUser).Update(f.CashierUser.Id, Edit(f.CashierUser, legacy.Id), default);
        var keep = await Users(f, f.AdminUser).Update(legacyUser.Id, Edit(legacyUser, legacy.Id) with { FirstName = "Kept" }, default);

        Assert.Equal("This role is inactive. Activate it or choose another role.", FieldError(assign.Result, "roleId"));
        Assert.IsType<OkObjectResult>(keep.Result);
    }

    // ---- H3: grant only what you hold ----

    [Fact]
    public async Task CreateRole_WithPermissionsTheCallerDoesNotHold_IsRejectedAndListsThem()
    {
        var f = await SeedAsync();

        // Phase 7: the services raise DomainValidationException (400 via the global handler) instead of the controller building the field error.
        var ex = await Assert.ThrowsAsync<DomainValidationException>(async () =>
            await Roles(f, f.ManagerUser).Create(new CreateRoleRequest("Auditor", null, ["Sales.View", "Reports.Profit", "Inventory.Adjust"]), default));

        Assert.Equal("permissionCodes", ex.Field);
        Assert.Equal("You can only grant permissions you hold yourself. Not held: Inventory.Adjust, Reports.Profit.", ex.Message);
        Assert.False(await f.Db.Roles.AnyAsync(r => r.Name == "Auditor"));
    }

    [Fact]
    public async Task CreateRole_WithHeldPermissions_Succeeds_AndAdministratorMayGrantAnything()
    {
        var f = await SeedAsync();

        var byManager = await Roles(f, f.ManagerUser).Create(new CreateRoleRequest("Viewer", null, ["Sales.View"]), default);
        var byAdmin = await Roles(f, f.AdminUser).Create(new CreateRoleRequest("Auditor", null, ["Reports.Profit"]), default);

        Assert.IsType<CreatedAtActionResult>(byManager.Result);
        Assert.IsType<CreatedAtActionResult>(byAdmin.Result);
    }

    [Fact]
    public async Task UpdateRole_CallerCannotAddUnheldPermissions_IncludingToTheirOwnRole()
    {
        var f = await SeedAsync();
        var current = await f.Db.RolePermissions.Where(rp => rp.RoleId == f.Manager.Id).Select(rp => rp.Permission.Code).ToArrayAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(async () =>
            await Roles(f, f.ManagerUser).Update(f.Manager.Id, new UpdateRoleRequest("User Manager", null, [.. current, "Purchase.Cancel"]), default));

        Assert.Equal(("permissionCodes", "You can only grant permissions you hold yourself. Not held: Purchase.Cancel."), (ex.Field, ex.Message));
        Assert.DoesNotContain("Purchase.Cancel", await f.Db.RolePermissions.Where(rp => rp.RoleId == f.Manager.Id).Select(rp => rp.Permission.Code).ToListAsync());
    }

    [Fact]
    public async Task UpdateRole_KeepingOrRemovingPermissionsTheCallerDoesNotHold_IsAllowed()
    {
        var f = await SeedAsync();
        // Cashier holds Sales.Create, which the manager does not hold; renaming keeps it, then dropping it is a reduction.
        var keep = await Roles(f, f.ManagerUser).Update(f.Cashier.Id, new UpdateRoleRequest("Counter Cashier", null, ["Sales.View", "Sales.Create"]), default);
        var drop = await Roles(f, f.ManagerUser).Update(f.Cashier.Id, new UpdateRoleRequest("Counter Cashier", null, ["Sales.View"]), default);

        Assert.IsType<OkObjectResult>(keep.Result);
        Assert.IsType<OkObjectResult>(drop.Result);
    }

    [Fact]
    public async Task DuplicateRole_NonAdministratorCopyingAdministratorOrUnheldRole_IsForbidden()
    {
        var f = await SeedAsync();

        var copyAdmin = await Roles(f, f.ManagerUser).Duplicate(f.Admin.Id, default);
        var copyCashier = await Roles(f, f.ManagerUser).Duplicate(f.Cashier.Id, default);
        var copyOwn = await Roles(f, f.ManagerUser).Duplicate(f.Manager.Id, default);

        Assert.StartsWith("You cannot duplicate this role.", Title(copyAdmin.Result, 403));
        Assert.Equal("You cannot duplicate this role. You can only grant permissions you hold yourself. Not held: Sales.Create.", Title(copyCashier.Result, 403));
        Assert.IsType<CreatedAtActionResult>(copyOwn.Result);
        Assert.Equal(4, await f.Db.Roles.CountAsync());
    }

    [Fact]
    public async Task DuplicateRole_AdministratorCopyingAdministrator_GetsAllPermissionsOnANonSystemRole()
    {
        var f = await SeedAsync();

        var result = await Roles(f, f.AdminUser).Duplicate(f.Admin.Id, default);

        var copy = Assert.IsType<RoleDetailDto>(Assert.IsType<CreatedAtActionResult>(result.Result).Value);
        Assert.False(copy.IsSystem);
        Assert.Equal(PermissionCatalog.All.Count, copy.PermissionCodes.Length);
    }

    // ---- H4: deactivation and inactive roles ----

    [Fact]
    public async Task DeactivateRole_WithActiveUsers_IsRejected()
    {
        var f = await SeedAsync();

        var result = await Roles(f, f.AdminUser).SetActive(f.Cashier.Id, new SetRoleActiveRequest(false), default);

        Assert.Equal("This role is assigned to 1 active user(s). Reassign them to another role first.", Title(result, 400));
        Assert.True((await f.Db.Roles.AsNoTracking().SingleAsync(r => r.Id == f.Cashier.Id)).IsActive);
    }

    [Fact]
    public async Task DeactivateRole_WhoseUsersAreAllDisabled_Succeeds_AndReactivatingIsAlwaysAllowed()
    {
        var f = await SeedAsync();
        var cashier = await f.Db.Users.SingleAsync(u => u.Id == f.CashierUser.Id);
        cashier.Status = UserStatus.Disabled;
        await f.Db.SaveChangesAsync();

        var off = await Roles(f, f.AdminUser).SetActive(f.Cashier.Id, new SetRoleActiveRequest(false), default);
        var on = await Roles(f, f.AdminUser).SetActive(f.Cashier.Id, new SetRoleActiveRequest(true), default);

        Assert.IsType<NoContentResult>(off);
        Assert.IsType<NoContentResult>(on);
    }

    [Fact]
    public async Task InactiveRole_GrantsNoPermissions_AndItsHolderIsNoLongerTreatedAsHoldingThem()
    {
        var f = await SeedAsync();
        await SetRoleActiveDirectlyAsync(f, f.Manager, false);

        var role = await f.Db.Roles.Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission).SingleAsync(r => r.Id == f.Manager.Id);
        Assert.Empty(PermissionResolver.Resolve(role));

        // Even with a still-valid token, management actions check the caller's current permissions.
        var result = await Roles(f, f.ManagerUser).Create(new CreateRoleRequest("Viewer", null, ["Sales.View"]), default);
        Assert.Equal("role_management_forbidden", ForbiddenCode(result.Result));
    }

    // ---- R2: role history ------------------------------------------------------------------------------------------------------------

    private static PagedResult<AuditEventDto> History(ActionResult<PagedResult<AuditEventDto>> r) =>
        Assert.IsType<PagedResult<AuditEventDto>>(Assert.IsType<OkObjectResult>(r.Result).Value);

    private static string[] Codes(System.Text.Json.JsonElement? snapshot) =>
        snapshot!.Value.GetProperty("permissions").EnumerateArray().Select(c => c.GetString()!).ToArray();

    [Fact]
    public async Task RoleHistory_RecordsCreateEditDeactivateReactivate_NewestFirst_WithWhoAndWhat_AndSkipsNoOpSaves()
    {
        var f = await SeedAsync();
        var created = Assert.IsType<RoleDetailDto>(Assert.IsType<CreatedAtActionResult>((await Roles(f, f.AdminUser).Create(new CreateRoleRequest("Auditor", null, ["Reports.Profit"]), default)).Result).Value);

        await Roles(f, f.AdminUser).Update(created.Id, new UpdateRoleRequest("Auditors", "Reads reports", ["Reports.Profit", "Sales.View"]), default);
        await Roles(f, f.AdminUser).Update(created.Id, new UpdateRoleRequest("Auditors", "Reads reports", ["Sales.View", "Reports.Profit"]), default); // no change: not recorded
        await Roles(f, f.AdminUser).SetActive(created.Id, new SetRoleActiveRequest(false), default);
        await Roles(f, f.AdminUser).SetActive(created.Id, new SetRoleActiveRequest(true), default);

        var history = History(await Roles(f, f.AdminUser).History(created.Id));

        Assert.Equal([RoleAuditActions.Reactivated, RoleAuditActions.Deactivated, RoleAuditActions.Updated, RoleAuditActions.Created], history.Items.Select(e => e.Action));
        Assert.All(history.Items, e => Assert.Equal(f.AdminUser.Id, e.ActorUserId));
        Assert.All(history.Items, e => Assert.False(string.IsNullOrEmpty(e.ActorName)));
        var edit = history.Items[2];
        Assert.Equal("Auditor", edit.Before!.Value.GetProperty("name").GetString());
        Assert.Equal("Auditors", edit.After!.Value.GetProperty("name").GetString());
        Assert.Equal(["Reports.Profit"], Codes(edit.Before));
        Assert.Equal(["Reports.Profit", "Sales.View"], Codes(edit.After));
        Assert.Equal(["Reports.Profit"], Codes(history.Items[3].After));
        Assert.False(history.Items[1].After!.Value.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task RoleHistory_Duplicate_IsRecordedOnTheCopy_WithItsSource_AndUnknownRoleIs404()
    {
        var f = await SeedAsync();

        var copy = Assert.IsType<RoleDetailDto>(Assert.IsType<CreatedAtActionResult>((await Roles(f, f.AdminUser).Duplicate(f.Cashier.Id, default)).Result).Value);
        var history = History(await Roles(f, f.AdminUser).History(copy.Id));

        var entry = Assert.Single(history.Items);
        Assert.Equal(RoleAuditActions.Duplicated, entry.Action);
        Assert.Equal(f.Cashier.Id, entry.After!.Value.GetProperty("sourceRoleId").GetGuid());
        Assert.IsType<NotFoundResult>((await Roles(f, f.AdminUser).History(Guid.NewGuid())).Result);
    }
}
