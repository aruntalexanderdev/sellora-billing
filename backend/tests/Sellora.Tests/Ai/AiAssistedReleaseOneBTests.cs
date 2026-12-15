using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Printing;
using Sellora.Domain.Roles;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Tests.Notifications;
using Sellora.Tests.TestData;
using static Sellora.Tests.Ai.AiAssistedSavePathTests;
using static Sellora.Tests.TestData.GovernanceWorld;

namespace Sellora.Tests.Ai;

/// <summary>
/// Release 1b (D16): the audit marker on the announcement, consignment, stock-transfer, print-settings, role, governance, user-access and role-assignment
/// save methods. Data-driven over one <see cref="SavePath"/> per method: one <c>ai.assist_accepted</c> event on the action's own target, never without the
/// marker, and a field the method does not allow (or a duplicate) is a 400 on <c>aiAssistedFields</c> that writes nothing.
/// </summary>
public class AiAssistedReleaseOneBTests
{
    private const string Text = "Stock audit moved to Sunday, 4 crates short";

    private static readonly MemoryCache Cache = new(new MemoryCacheOptions { SizeLimit = 1024 });

    private static async Task<string> AuditCountAsync(SelloraDbContext db) => (await db.AuditEvents.AsNoTracking().CountAsync()).ToString();

    private static SavePath P(string target, string field, Func<IReadOnlyList<AiAssistedField>?, string?, string?, Task<Guid>> save, Func<Task<string>> snapshot, SelloraDbContext db) =>
        new(target, field, "notes", false, save, snapshot, db);

    // ---------------------------------------------------------------- worlds

    private static async Task<SavePath> BuildAsync(string name)
    {
        switch (name)
        {
            // ---- announcements
            case "AnnouncementCreate":
            case "AnnouncementRecall":
            {
                var w = new RbacWorld();
                var kit = new NotificationKit(w.Db);
                var (_, sender) = kit.CompanyWide("sender", "Notifications.Announce");
                kit.BranchMember("reader", ["Sales.View"], w.B1.Id);
                AnnouncementService Service()
                {
                    var ctx = NotificationKit.Context(sender);
                    return new AnnouncementService(w.Db, ctx, new EffectivePermissionService(w.Db, Cache, ctx), kit.Publisher(sender), BranchContext.Unrestricted());
                }
                CreateAnnouncementInput Input(string message, string? key, IReadOnlyList<AiAssistedField>? marks) =>
                    new("Stock audit", message, "Info", [w.B1.Id], [], null, null, key) { AiAssistedFields = marks };
                if (name == "AnnouncementCreate")
                {
                    return P(AuditTargets.Announcement, "message", async (m, text, key) => (await Service().CreateAsync(Input(text!, key, m))).Id,
                        async () => (await w.Db.Announcements.AsNoTracking().CountAsync()).ToString(), w.Db);
                }
                var item = await Service().CreateAsync(Input("Keep aisles clear.", null, null));
                return P(AuditTargets.Announcement, "reason", async (m, text, _) =>
                {
                    await Service().RecallAsync(item.Id, text, "c", m);
                    return item.Id;
                }, async () => (await w.Db.Announcements.AsNoTracking().CountAsync(a => a.RecalledAt != null)).ToString() + await AuditCountAsync(w.Db), w.Db);
            }

            // ---- consignment
            case "ConsignmentReject":
            {
                var w = await ShipmentWorld.CreateAsync(100m);
                var (ready, _) = await w.ReadyAsync(boxes: 5m);
                var c = ready.Consignments.Single();
                await w.DispatchAsync(ready.Id);
                var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 5m);
                return P(AuditTargets.Consignment, "reason", async (m, text, key) =>
                {
                    await using var db = w.T.Db(w.Blr);
                    await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).RejectAsync(c.Id, receipt!.Id,
                        new RejectReceiptInput(text, key) { AiAssistedFields = m }, w.UserId);
                    return c.Id;
                }, async () => { await using var db = w.T.Db(); return (await db.ConsignmentReceipts.AsNoTracking().CountAsync(r => r.Status == ConsignmentReceiptStatus.RejectedForCorrection)).ToString() + await AuditCountAsync(db); }, w.T.Db());
            }
            case "ConsignmentDisposition":
            {
                var w = await ShipmentWorld.CreateAsync(100m);
                var (ready, _) = await w.ReadyAsync(boxes: 5m);
                var c = ready.Consignments.Single();
                await w.DispatchAsync(ready.Id);
                var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 3m, damaged: 1m, rejected: 1m);
                await w.PostAsync(c.Id, receipt!.Id);
                return P(AuditTargets.Consignment, "reason", async (m, text, key) =>
                {
                    await using var db = w.T.Db(w.Main);
                    await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).DispositionAsync(c.Id,
                        new RecordDispositionInput(text, [new DispositionLineInput(c.Lines.Single().Id, DispositionBucket.Damaged, DispositionAction.WriteOff, 1m)], key) { AiAssistedFields = m }, w.UserId);
                    return c.Id;
                }, async () => { await using var db = w.T.Db(); return (await db.ConsignmentDispositions.CountAsync()).ToString() + await AuditCountAsync(db); }, w.T.Db());
            }

            // ---- stock transfers
            case "TransferApprove":
            {
                var t = await TransferWorld.CreateAsync();
                await t.StockPenAsync(t.L.MainStore, 100m);
                var requested = await t.RequestedAsync(t.L.MainStore, t.L.BlrStore, t.Pen(t.Box, 5m));
                var line = (await t.ReloadAsync(requested.Id)).Lines.Single();
                return P(AuditTargets.StockTransfer, "reason", async (m, text, _) =>
                {
                    await using var db = t.Db(t.Main);
                    await new StockTransferService(db, TransferWorld.Everything()).ApproveAsync(requested.Id,
                        new ApproveStockTransferInput([new ApproveStockTransferLineInput(line.Id, 1m)], text) { AiAssistedFields = m }, t.W.UserId);
                    return requested.Id;
                }, async () => { await using var db = t.Db(); return (await db.StockTransfers.AsNoTracking().SingleAsync()).Status.ToString() + await AuditCountAsync(db); }, t.Db());
            }
            case "TransferResolve":
            {
                var t = await TransferWorld.CreateAsync();
                await t.StockPenAsync(t.L.MainStore, 100m);
                var approved = await t.ApprovedAsync(t.L.MainStore, t.L.BlrStore, t.Pen(t.Box, 5m));
                await t.DispatchAsRequestedAsync(approved.Id);
                var line = (await t.ReloadAsync(approved.Id)).Lines.Single();
                return P(AuditTargets.StockTransfer, "reason", async (m, text, key) =>
                {
                    await t.ResolveAsync(approved.Id, new ResolveStockTransferInput(text!, [new ResolveStockTransferLineInput(line.Id, StockTransferResolution.WriteOff)], key) { AiAssistedFields = m });
                    return approved.Id;
                }, async () => { await using var db = t.Db(); return (await db.StockTransfers.AsNoTracking().SingleAsync()).Status.ToString() + await AuditCountAsync(db); }, t.Db());
            }

            // ---- print settings
            case "PrintCompany":
            case "PrintBranch":
            {
                var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
                var db = TestCompany.NewDb(options);
                Guid? branch = name == "PrintBranch" ? TestCompany.MainBranchId : null;
                return P(AuditTargets.PrintSettings, "footerText", async (m, text, _) =>
                {
                    var row = await new PrintSettingsService(db).UpsertAsync(branch, Draft(footer: text), Guid.NewGuid(), m);
                    return row!.Id;
                }, async () => (await db.PrintSettings.AsNoTracking().CountAsync()).ToString(), db);
            }

            // ---- roles
            case "RoleCreate":
            case "RoleUpdate":
            {
                var w = new RbacWorld();
                var (u, mem) = w.CompanyWideWith("admin", w.Administrator);
                var admin = await w.ActorOfAsync(u, mem);
                if (name == "RoleCreate")
                {
                    return P(AuditTargets.Role, "description", async (m, text, _) =>
                        (await w.Roles.CreateAsync(admin, new CreateRoleInput("Cashier", text, ["Sales.View"], null, null) { AiAssistedFields = m })).Id,
                        async () => (await w.Db.Roles.AsNoTracking().CountAsync()).ToString(), w.Db);
                }
                var role = w.CompanyRole("Seller", "Sales.View");
                return P(AuditTargets.Role, "description", async (m, text, _) =>
                {
                    await w.Roles.UpdateAsync(admin, role.Id, new UpdateRoleInput("Seller", text, ["Sales.View"], null, null) { AiAssistedFields = m });
                    return role.Id;
                }, async () => (await w.Db.Roles.AsNoTracking().SingleAsync(r => r.Id == role.Id)).Description ?? "", w.Db);
            }

            // ---- governance
            case "GovernanceAddMember":
            {
                var w = new GovernanceWorld();
                var (owner, _) = w.AddOwner("owner1");
                var staff = w.AddUser("staff1");
                return P(AuditTargets.GovernanceMember, "reason", async (m, text, _) =>
                    await w.Service.AddMemberAsync(Actor(owner), new AddGovernanceMemberInput(staff.Id, GovernanceTitle.Director, null, text) { AiAssistedFields = m }, default),
                    async () => (await w.Db.CompanyGovernanceMembers.AsNoTracking().CountAsync()).ToString(), w.Db);
            }
            case "GovernanceChangeTitle":
            case "GovernanceSetPermissions":
            case "GovernanceEndMember":
            {
                var w = new GovernanceWorld();
                var (owner, _) = w.AddOwner("owner1");
                var staff = w.AddUser("staff1");
                var member = w.AddMember(staff, GovernanceTitle.Director, View);
                return name switch
                {
                    "GovernanceChangeTitle" => P(AuditTargets.GovernanceMember, "reason", async (m, text, _) =>
                    {
                        await w.Service.ChangeTitleAsync(Actor(owner), member.Id, GovernanceTitle.BoardMember, text, m, default);
                        return member.Id;
                    }, async () => w.Reload(member).Title.ToString(), w.Db),
                    "GovernanceSetPermissions" => P(AuditTargets.GovernanceMember, "reason", async (m, text, _) =>
                    {
                        await w.Service.SetPermissionsAsync(Actor(owner), member.Id, [View, Members], text, m, default);
                        return member.Id;
                    }, async () => string.Join(",", w.CodesOf(member)), w.Db),
                    _ => P(AuditTargets.GovernanceMember, "reason", async (m, text, _) =>
                    {
                        await w.Service.EndMemberAsync(Actor(owner), member.Id, text, m, default);
                        return member.Id;
                    }, async () => w.Reload(member).Status.ToString(), w.Db),
                };
            }
            case "GovernanceGrantAdministrator":
            case "GovernanceRemoveAdministrator":
            {
                var w = new GovernanceWorld();
                var (owner, _) = w.AddOwner("owner1");
                var d = w.AddUser("delegate1");
                w.AddMember(d, GovernanceTitle.DelegatedAdministrator, View, Admins);
                var staff = w.AddUser("staff1");
                var extra = w.AddUser("extraadmin", w.AdminRole);
                Guid MembershipOf(User user) { w.Db.ChangeTracker.Clear(); return w.Db.UserCompanyMemberships.AsEnumerable().Single(x => x.UserId == user.Id).Id; }
                if (name == "GovernanceGrantAdministrator")
                {
                    return P(AuditTargets.Membership, "reason", async (m, text, _) =>
                    {
                        await w.Service.GrantAdministratorAsync(Actor(d), staff.Id, text, m, default);
                        return MembershipOf(staff);
                    }, async () => (await Rbac.ActiveRoleIdsAsync(w.Db, staff.Id)).Count.ToString(), w.Db);
                }
                _ = owner;
                return P(AuditTargets.Membership, "reason", async (m, text, _) =>
                {
                    await w.Service.RemoveAdministratorAsync(Actor(d), extra.Id, w.StaffRole.Id, text, m, default);
                    return MembershipOf(extra);
                }, async () => string.Join(",", (await Rbac.ActiveRoleIdsAsync(w.Db, extra.Id)).Order()), w.Db);
            }

            // ---- user access
            case "AccessAddAssignment":
            case "AccessEndAssignment":
            case "AccessSetPrimary":
            case "AccessSetScope":
            case "AccessSetStatus":
            case "AccessReassign":
            {
                var w = new RbacWorld();
                var b3 = BranchBuilder.Extra("B3");
                w.Db.Add(b3);
                await w.Db.SaveChangesAsync();
                w.Db.ChangeTracker.Clear();
                var (adminUser, _) = w.CompanyWideWith("admin", w.Administrator);
                var actor = new AccessActor(adminUser.Id, true, true, "c");
                var (user, member) = w.BranchMemberWith("target", w.CompanyRole("Seller", "Sales.View"), w.B1, w.B2);
                Guid Active(Guid branchId) { w.Db.ChangeTracker.Clear(); return w.Db.UserBranchAssignments.AsEnumerable().Single(a => a.UserCompanyMembershipId == member.Id && a.BranchId == branchId && a.Status == AssignmentStatus.Active).Id; }
                var snapshot = async () => { w.Db.ChangeTracker.Clear(); return (await w.Db.UserCompanyMemberships.AsNoTracking().SingleAsync(x => x.Id == member.Id)).AccessVersion.ToString(); };
                switch (name)
                {
                    case "AccessAddAssignment":
                        // The target holds only B1 here, so B2 can be added.
                        w.Db.ChangeTracker.Clear();
                        var second = w.Db.UserBranchAssignments.AsEnumerable().Single(a => a.UserCompanyMembershipId == member.Id && a.BranchId == w.B2.Id);
                        w.Db.UserBranchAssignments.Remove(second);
                        await w.Db.SaveChangesAsync();
                        return P(AuditTargets.BranchAssignment, "reason", async (m, text, _) =>
                            (await new UserAccessService(w.Db).AddAssignmentAsync(actor, user.Id, w.B2.Id, false, text, m)).Id, snapshot, w.Db);
                    case "AccessEndAssignment":
                        return P(AuditTargets.BranchAssignment, "reason", async (m, text, _) =>
                        {
                            var id = Active(w.B2.Id);
                            await new UserAccessService(w.Db).EndAssignmentAsync(actor, user.Id, id, text, m);
                            return id;
                        }, snapshot, w.Db);
                    case "AccessSetPrimary":
                        return P(AuditTargets.BranchAssignment, "reason", async (m, text, _) =>
                        {
                            w.Db.ChangeTracker.Clear();
                            await new UserAccessService(w.Db).SetPrimaryAsync(actor, user.Id, w.B2.Id, text, m);
                            return Active(w.B2.Id);
                        }, snapshot, w.Db);
                    case "AccessSetScope":
                        return P(AuditTargets.Membership, "reason", async (m, text, _) =>
                        {
                            await new UserAccessService(w.Db).SetScopeAsync(actor, user.Id, new SetAccessScopeInput(CompanyAccessScope.CompanyWide, null, null, text) { AiAssistedFields = m });
                            return member.Id;
                        }, snapshot, w.Db);
                    case "AccessSetStatus":
                        return P(AuditTargets.Membership, "reason", async (m, text, _) =>
                        {
                            await new UserAccessService(w.Db).SetStatusAsync(actor, user.Id, new SetMembershipStatusInput(MembershipStatus.Suspended, text, null, null, null) { AiAssistedFields = m });
                            return member.Id;
                        }, snapshot, w.Db);
                    default:
                        return P(AuditTargets.Membership, "reason", async (m, text, _) =>
                        {
                            var from = Active(w.B2.Id);
                            await new UserAccessService(w.Db).ReassignAsync(actor, user.Id, new ReassignInput([from], b3.Id, false, text) { AiAssistedFields = m });
                            return member.Id;
                        }, snapshot, w.Db);
                }
            }

            // ---- role assignments
            case "RoleAssign":
            case "RoleAssignEnd":
            {
                var w = new RbacWorld();
                var (u, mem) = w.CompanyWideWith("admin", w.Administrator);
                var admin = await w.ActorOfAsync(u, mem);
                var (target, targetMembership) = w.CompanyWideWith("target", w.CompanyRole("Empty"));
                var role = w.CompanyRole("Seller", "Sales.View");
                var snapshot = async () => (await w.Db.UserRoleAssignments.AsNoTracking().CountAsync(a => a.UserCompanyMembershipId == targetMembership.Id && a.Status == AssignmentStatus.Active)).ToString();
                if (name == "RoleAssign")
                {
                    return P(AuditTargets.RoleAssignment, "reason", async (m, text, _) =>
                        (await w.Assignments.AssignAsync(admin, target.Id, role.Id, text, m)).Id, snapshot, w.Db);
                }
                var row = await w.Assignments.AssignAsync(admin, target.Id, role.Id, "hired");
                return P(AuditTargets.RoleAssignment, "reason", async (m, text, _) =>
                {
                    await w.Assignments.EndAsync(admin, target.Id, row.Id, text, m);
                    return row.Id;
                }, snapshot, w.Db);
            }
            default: throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    private static PrintSettingsInput Draft(string? header = null, string? footer = null, string? terms = null) =>
        new(header, footer, terms, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, [], null);

    public static TheoryData<string> AllPaths() => new()
    {
        "AnnouncementCreate", "AnnouncementRecall", "ConsignmentReject", "ConsignmentDisposition", "TransferApprove", "TransferResolve", "PrintCompany", "PrintBranch",
        "RoleCreate", "RoleUpdate", "GovernanceAddMember", "GovernanceChangeTitle", "GovernanceSetPermissions", "GovernanceEndMember", "GovernanceGrantAdministrator",
        "GovernanceRemoveAdministrator", "AccessAddAssignment", "AccessEndAssignment", "AccessSetPrimary", "AccessSetScope", "AccessSetStatus", "AccessReassign", "RoleAssign", "RoleAssignEnd",
    };

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithTheMarker_WritesExactlyOneEvent_OnTheActionsOwnTarget_WithNoFreeText(string path)
    {
        var p = await BuildAsync(path);

        var target = await p.Save([AiAudit.F(p.Field, AiAssistMode.Shorter, "ml")], Text, null);

        var e = Assert.Single(await AiAudit.EventsAsync(p.Db));
        AiAudit.AssertMarker(e, p.TargetType, target, p.Field, AiAssistMode.Shorter, "ml", Text);
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithoutTheMarker_WritesNoEvent(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        await p.Save(null, Text, null);

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
        Assert.NotEqual(before, await p.Snapshot());
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithAFieldTheMethodDoesNotAllow_Is400OnAiAssistedFields_AndWritesNothing(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        foreach (var bad in new IReadOnlyList<AiAssistedField>[] { [AiAudit.F(p.Disallowed)], [AiAudit.F("bogus")], [AiAudit.F(p.Field), AiAudit.F(p.Field)], [AiAudit.F(p.Field, language: "xx")] })
        {
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => p.Save(bad, Text, null));
            Assert.Equal("aiAssistedFields", ex.Field);
        }

        Assert.Equal(before, await p.Snapshot());
        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    [Theory]
    [InlineData("AnnouncementCreate")]
    [InlineData("PrintCompany")]
    [InlineData("RoleCreate")]
    public async Task Save_WithABlankValue_WritesNoEvent_AndTheSaveStillHappens(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        if (path == "AnnouncementCreate") // the message is required: a blank one is a refused save, not an event
        {
            await Assert.ThrowsAsync<DomainValidationException>(() => p.Save([AiAudit.F(p.Field)], "  ", null));
            Assert.Equal(before, await p.Snapshot());
        }
        else
        {
            await p.Save([AiAudit.F(p.Field)], "  ", null);
            Assert.NotEqual(before, await p.Snapshot());
        }

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    // ---------------------------------------------------------------- idempotency and replays

    [Theory]
    [InlineData("AnnouncementCreate")]
    [InlineData("ConsignmentReject")]
    [InlineData("ConsignmentDisposition")]
    [InlineData("TransferResolve")]
    public async Task Save_ReplayedWithTheSameIdempotencyKey_WritesTheMarkerOnce(string path)
    {
        var p = await BuildAsync(path);
        var marks = new[] { AiAudit.F(p.Field) };

        var first = await p.Save(marks, Text, "key-1");
        var before = await p.Snapshot();
        try { await p.Save(marks, Text, "key-1"); } catch (DomainValidationException) { /* a replay may also be refused outright; either way nothing is written */ }

        Assert.Equal(before, await p.Snapshot());
        var e = Assert.Single(await AiAudit.EventsAsync(p.Db));
        Assert.Equal(first, e.TargetId);
    }

    [Theory]
    [InlineData("AnnouncementCreate")]
    [InlineData("ConsignmentReject")]
    [InlineData("ConsignmentDisposition")]
    [InlineData("TransferResolve")]
    public async Task Save_WithAnInvalidMarker_AndAnIdempotencyKey_WritesNothing(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => p.Save([AiAudit.F("bogus")], Text, "key-2"));

        Assert.Equal("aiAssistedFields", ex.Field);
        Assert.Equal(before, await p.Snapshot());
        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    [Fact]
    public async Task TransferApprove_RepeatedOnAnAlreadyApprovedTransfer_WritesNoSecondEvent()
    {
        var p = await BuildAsync("TransferApprove");
        var marks = new[] { AiAudit.F("reason") };

        await p.Save(marks, Text, null);
        await p.Save(marks, Text, null);

        Assert.Single(await AiAudit.EventsAsync(p.Db));
    }

    [Fact]
    public async Task TransferApprove_WithoutReduction_AndAMarker_WritesNoEvent()
    {
        var t = await TransferWorld.CreateAsync();
        await t.StockPenAsync(t.L.MainStore, 100m);
        var requested = await t.RequestedAsync(t.L.MainStore, t.L.BlrStore, t.Pen(t.Box, 5m));

        await using (var db = t.Db(t.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything()).ApproveAsync(requested.Id,
                new ApproveStockTransferInput(null, Text) { AiAssistedFields = [AiAudit.F("reason")] }, t.W.UserId);
        }

        await using var q = t.Db();
        Assert.Equal(StockTransferStatus.Approved, (await q.StockTransfers.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await AiAudit.EventsAsync(q));
    }

    // ---------------------------------------------------------------- print settings: three fields, inherited branch value

    private static async Task<SelloraDbContext> PrintDbAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task PrintSettings_AllThreeTextFields_AreAccepted_OneEventEach()
    {
        var db = await PrintDbAsync();

        var row = await new PrintSettingsService(db).UpsertAsync(null, Draft("Shop\nAddress", "Thanks", "No returns"), Guid.NewGuid(),
            [AiAudit.F("headerLines"), AiAudit.F("footerText", AiAssistMode.Shorter), AiAudit.F("termsText", AiAssistMode.TranslateToEnglish, "ml")]);

        var events = await AiAudit.EventsAsync(db);
        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal((AuditTargets.PrintSettings, row!.Id), (e.TargetType, e.TargetId)));
        Assert.Equal(["footerText", "headerLines", "termsText"], events.Select(e => System.Text.Json.JsonDocument.Parse(e.After!).RootElement.GetProperty("field").GetString()!).Order().ToArray());
    }

    [Fact]
    public async Task PrintSettings_FourMarkers_AreRejected_AndNothingIsSaved()
    {
        var db = await PrintDbAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => new PrintSettingsService(db).UpsertAsync(null, Draft("a", "b", "c"), Guid.NewGuid(),
            [AiAudit.F("headerLines"), AiAudit.F("footerText"), AiAudit.F("termsText"), AiAudit.F("headerLines")]));

        Assert.Equal("aiAssistedFields", ex.Field);
        Assert.Empty(db.PrintSettings);
        Assert.Empty(await AiAudit.EventsAsync(db));
    }

    [Fact]
    public async Task PrintSettings_BranchOverrideLeftNull_WritesNoEventForThatField()
    {
        var db = await PrintDbAsync();

        await new PrintSettingsService(db).UpsertAsync(TestCompany.MainBranchId, Draft(footer: "Branch footer"), Guid.NewGuid(),
            [AiAudit.F("footerText"), AiAudit.F("termsText")]); // terms inherit: nothing saved, nothing recorded

        var e = Assert.Single(await AiAudit.EventsAsync(db));
        Assert.Contains("footerText", e.After!);
    }

    [Fact]
    public async Task PrintSettings_NotesIsNotAnAllowedField()
    {
        var db = await PrintDbAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => new PrintSettingsService(db).UpsertAsync(null, Draft(footer: "x"), Guid.NewGuid(), [AiAudit.F("notes")]));

        Assert.Equal("aiAssistedFields", ex.Field);
    }

    // ---------------------------------------------------------------- AiAssistAudit.Validate: the count limit follows the allow-list

    [Fact]
    public void Validate_ThreeDistinctFields_AreAcceptedWhereThreeAreAllowed() =>
        AiAssistAudit.Validate([AiAudit.F("headerLines"), AiAudit.F("footerText"), AiAudit.F("termsText")], AiAssistAudit.HeaderLines, AiAssistAudit.FooterText, AiAssistAudit.TermsText);

    [Fact]
    public void Validate_FourEntries_AreRejectedWhereThreeAreAllowed()
    {
        var ex = Assert.Throws<DomainValidationException>(() => AiAssistAudit.Validate(
            [AiAudit.F("headerLines"), AiAudit.F("footerText"), AiAudit.F("termsText"), AiAudit.F("headerLines")], AiAssistAudit.HeaderLines, AiAssistAudit.FooterText, AiAssistAudit.TermsText));

        Assert.Equal("aiAssistedFields", ex.Field);
        Assert.Contains("At most 3", ex.Message);
    }

    [Theory]
    [InlineData("message")]
    [InlineData("description")]
    public void Validate_SingleFieldMethods_AcceptTheirField_AndRejectTwoEntries(string field)
    {
        AiAssistAudit.Validate([AiAudit.F(field)], field);

        var ex = Assert.Throws<DomainValidationException>(() => AiAssistAudit.Validate([AiAudit.F(field), AiAudit.F("reason")], field));
        Assert.Equal("aiAssistedFields", ex.Field);
        Assert.Contains("At most 1", ex.Message);
    }
}
