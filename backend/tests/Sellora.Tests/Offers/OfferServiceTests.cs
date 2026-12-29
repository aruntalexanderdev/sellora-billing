using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Notifications;
using Sellora.Domain.Offers;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Offers;

/// <summary>R5a lifecycle: AC10-AC13 and BR6-BR12, BR27 at service level. The clock is fixed at 2026-12-28 14:00 India time.</summary>
public class OfferServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 8, 30, 0, TimeSpan.Zero);
    private static readonly DateTime Start = new(2026, 12, 26), End = new(2027, 1, 3);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At { get; set; } = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed class Permissions(EffectivePermissionSet set) : IEffectivePermissionService
    {
        public Task<EffectivePermissionSet> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default) => Task.FromResult(set);
        public Task<EffectivePermissionSet> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(set);
    }

    private sealed class Outbox : INotificationPublisher
    {
        public List<NotificationEvent> Sent { get; } = [];
        public List<Guid> Closed { get; } = [];
        public Task PublishAsync(NotificationEvent e, CancellationToken ct = default) { Sent.Add(e); return Task.CompletedTask; }
        public Task CloseActionsAsync(Guid subjectId, IReadOnlyCollection<string> actionTypes, CancellationToken ct = default) { Closed.Add(subjectId); return Task.CompletedTask; }
    }

    private sealed class World
    {
        public required DbContextOptions<SelloraDbContext> Options { get; init; }
        public required Guid Kochi { get; init; }
        public required Guid Thrissur { get; init; }
        public required ProductUnit Pc { get; init; }
        public required Guid CategoryId { get; init; }
        public required Guid UserId { get; init; }
        public Clock Clock { get; } = new();
        public Outbox Outbox { get; } = new();

        private OfferService Service(SelloraDbContext db, EffectivePermissionSet set) => new(db, new Permissions(set), new BusinessClock(db, Clock), Outbox);

        public OfferService Company(params string[] codes) => Service(Db(),
            new EffectivePermissionSet(false, (codes.Length > 0 ? codes : ["Offers.View", "Offers.Manage", "Offers.Approve"]).ToHashSet(), new Dictionary<Guid, IReadOnlySet<string>>()));

        /// <summary>A branch role at <paramref name="branch"/>, working there.</summary>
        public OfferService Branch(Guid branch, params string[] codes) => Service(At(branch),
            new EffectivePermissionSet(false, new HashSet<string>(), new Dictionary<Guid, IReadOnlySet<string>> { [branch] = (codes.Length > 0 ? codes : ["Offers.View", "Offers.Manage"]).ToHashSet() }));

        /// <summary>A company role, but a member of one branch only.</summary>
        public OfferService LimitedMember(Guid branch) => Service(At(branch),
            new EffectivePermissionSet(false, new HashSet<string> { "Offers.View", "Offers.Manage", "Offers.Approve" }, new Dictionary<Guid, IReadOnlySet<string>>()));

        private SelloraDbContext At(Guid branch)
        {
            var context = new BranchContext();
            context.Set(branch, new HashSet<Guid> { branch }, branch, branch);
            return new SelloraDbContext(Options, TestCompany.Context, context);
        }

        public SelloraDbContext Db() => new(Options, TestCompany.Context, TestCompany.Branch); // not NewDb: it seeds the main branch each time

        public OfferInput Input(string name = "Snack Week") =>
            new(name, OfferKind.LinePercent, 10m, Start, End, [new OfferTargetInput(OfferTargetType.Product, Pc.ProductId)], AllBranches: true);
    }

    private static async Task<World> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = TestCompany.NewDb(options);
        var user = TestUsers.Admin();
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var kochi = BranchBuilder.Extra("KOC", "Kochi");
        var thrissur = BranchBuilder.Extra("TSR", "Thrissur");
        var category = new ProductCategory { Id = Guid.NewGuid(), Code = "SNK", Name = "Snacks", CreatedAt = DateTime.UtcNow };
        var piece = TestUnits.Piece();
        db.AddRange(user.Role, user, inr, new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id }, kochi, thrissur, category, piece);
        await db.SaveChangesAsync();
        var product = new Product { Id = Guid.NewGuid(), Sku = "CHP", Name = "Banana Chips", BaseUnitId = piece.Id };
        var pc = new ProductUnit { Id = Guid.NewGuid(), ProductId = product.Id, UnitId = piece.Id, IsBaseUnit = true, ConversionFactorToBase = 1m };
        db.AddRange(product, pc);
        await db.SaveChangesAsync();
        return new World { Options = options, Kochi = kochi.Id, Thrissur = thrissur.Id, Pc = pc, CategoryId = category.Id, UserId = user.Id };
    }

    private static async Task<OfferView> PendingAsync(World w)
    {
        var draft = await w.Branch(w.Kochi).CreateAsync(w.Input(), w.UserId);
        return (await w.Branch(w.Kochi).SubmitAsync(draft.Offer.Id, draft.Offer.Version, w.UserId))!;
    }

    private static async Task<OfferView> ApprovedBranchOfferAsync(World w)
    {
        var pending = await PendingAsync(w);
        return (await w.Company().ApproveAsync(pending.Offer.Id, pending.Offer.Version, w.UserId))!;
    }

    private static async Task<OfferView> CompanyOfferAsync(World w, OfferInput? input = null)
    {
        var draft = await w.Company().CreateAsync(input ?? w.Input(), w.UserId);
        return (await w.Company().SubmitAsync(draft.Offer.Id, draft.Offer.Version, w.UserId))!;
    }

    private static async Task<string> FieldAsync(Func<Task> action) => Assert.Single((await Assert.ThrowsAsync<DomainValidationException>(action)).Errors).Field;

    // ---- company offers (BR6) ----

    [Fact]
    public async Task CompanyOffer_IsApprovedOnSubmit_WithTheCreatorAsApprover_AndNobodyIsNotified()
    {
        var w = await SeedAsync();

        var offer = await CompanyOfferAsync(w);

        Assert.Equal((OfferDisplayStatus.Active, (Guid?)null, true), (offer.Status, offer.Offer.BranchId, offer.Offer.AllBranches));
        Assert.Equal((w.UserId, w.UserId), (offer.Offer.SubmittedByUserId, offer.Offer.DecidedByUserId));
        Assert.Equal([OfferAction.Edit, OfferAction.Pause, OfferAction.End], offer.Actions);
        Assert.Equal([PriceLevel.Retail], offer.Offer.PriceLevels.Select(l => l.PriceLevel)); // BR26 default
        Assert.Empty(w.Outbox.Sent);
    }

    [Fact]
    public async Task CompanyOffer_Edited_StaysApproved()
    {
        var w = await SeedAsync();
        var offer = await CompanyOfferAsync(w);

        var edited = await w.Company().UpdateAsync(offer.Offer.Id, w.Input() with { Value = 25m, Targets = [new(OfferTargetType.Category, CategoryId: w.CategoryId)] }, offer.Offer.Version, w.UserId);

        Assert.Equal((OfferDisplayStatus.Active, 25m), (edited!.Status, edited.Offer.Value));
        await using var db = w.Db();
        Assert.Equal(OfferTargetType.Category, (await db.OfferTargets.SingleAsync()).TargetType);
    }

    // ---- branch offers (AC10-AC12) ----

    [Fact]
    public async Task BranchOffer_BelongsToTheWorkingBranch_WhateverTheRequestSays_AndWaitsForTheCompany()
    {
        var w = await SeedAsync();

        var draft = await w.Branch(w.Kochi).CreateAsync(w.Input() with { AllBranches = true, BranchIds = [w.Thrissur] }, w.UserId);
        var pending = await w.Branch(w.Kochi).SubmitAsync(draft.Offer.Id, draft.Offer.Version, w.UserId);

        Assert.Equal((w.Kochi, false, 0), (draft.Offer.BranchId!.Value, draft.Offer.AllBranches, draft.Offer.Branches.Count));
        Assert.Equal([OfferAction.Edit, OfferAction.Submit, OfferAction.Delete], draft.Actions);
        Assert.Equal(OfferDisplayStatus.Pending, pending!.Status);
        var sent = Assert.Single(w.Outbox.Sent);
        Assert.Equal((NotificationTypes.OfferApprovalNeeded, NotificationKinds.Action, "Offers.Approve"), (sent.Type, sent.Kind, sent.RequiredPermissions.Single()));
        Assert.Equal([(Guid?)null], sent.AudienceBranches); // company-wide holders only
        Assert.Equal(w.Kochi, sent.LabelBranchId);
    }

    [Fact]
    public async Task Approve_MakesItActive_ClosesTheTask_AndTellsTheBranch()
    {
        var w = await SeedAsync();

        var approved = await ApprovedBranchOfferAsync(w);

        Assert.Equal(OfferDisplayStatus.Active, approved.Status);
        Assert.Contains(approved.Offer.Id, w.Outbox.Closed);
        var sent = w.Outbox.Sent.Last();
        Assert.Equal((NotificationTypes.OfferApproved, "Offers.Manage", (Guid?)w.Kochi), (sent.Type, sent.RequiredPermissions.Single(), sent.AudienceBranches.Single()));
    }

    [Fact]
    public async Task Reject_NeedsAReason_TellsTheBranch_AndTheCorrectedOfferCanBeSubmittedAgain()
    {
        var w = await SeedAsync();
        var pending = await PendingAsync(w);

        Assert.Equal("reason", await FieldAsync(() => w.Company().RejectAsync(pending.Offer.Id, pending.Offer.Version, "  ", w.UserId)));
        var rejected = await w.Company().RejectAsync(pending.Offer.Id, pending.Offer.Version, "40% is too high", w.UserId);
        Assert.Equal((OfferDisplayStatus.Rejected, "40% is too high"), (rejected!.Status, rejected.Offer.RejectionReason));
        Assert.Equal(NotificationTypes.OfferRejected, w.Outbox.Sent.Last().Type);

        var branch = w.Branch(w.Kochi);
        var corrected = await branch.UpdateAsync(rejected.Offer.Id, w.Input() with { Value = 5m }, rejected.Offer.Version, w.UserId);
        Assert.Equal(OfferDisplayStatus.Draft, corrected!.Status);
        Assert.DoesNotContain(OfferAction.Delete, corrected.Actions); // it was submitted once: kept for the history
        var again = await w.Branch(w.Kochi).SubmitAsync(corrected.Offer.Id, corrected.Offer.Version, w.UserId);
        Assert.Equal((OfferDisplayStatus.Pending, (string?)null), (again!.Status, again.Offer.RejectionReason));
    }

    [Fact]
    public async Task EditingTheTermsOfAnApprovedBranchOffer_NeedsApprovalAgain_ButTheInternalNoteDoesNot()
    {
        var w = await SeedAsync();
        var approved = await ApprovedBranchOfferAsync(w);

        var noted = await w.Branch(w.Kochi).UpdateAsync(approved.Offer.Id, w.Input() with { Description = "For the festival" }, approved.Offer.Version, w.UserId);
        Assert.Equal(OfferDisplayStatus.Active, noted!.Status);

        var changed = await w.Branch(w.Kochi).UpdateAsync(approved.Offer.Id, w.Input() with { Description = "For the festival", Value = 11m }, noted.Offer.Version, w.UserId);
        Assert.Equal((OfferDisplayStatus.Pending, (Guid?)null), (changed!.Status, changed.Offer.DecidedByUserId));
        Assert.Equal(NotificationTypes.OfferApprovalNeeded, w.Outbox.Sent.Last().Type);
    }

    [Fact]
    public async Task CompanyEditOfABranchOffer_KeepsItApproved_OnlyForAUserWhoMayApprove()
    {
        var w = await SeedAsync();
        var approved = await ApprovedBranchOfferAsync(w);

        var byApprover = await w.Company().UpdateAsync(approved.Offer.Id, w.Input() with { Value = 11m }, approved.Offer.Version, w.UserId);
        Assert.Equal((OfferDisplayStatus.Active, (Guid?)w.Kochi), (byApprover!.Status, byApprover.Offer.BranchId));

        var byManager = await w.Company("Offers.View", "Offers.Manage").UpdateAsync(approved.Offer.Id, w.Input() with { Value = 12m }, byApprover.Offer.Version, w.UserId);
        Assert.Equal(OfferDisplayStatus.Pending, byManager!.Status);
    }

    // ---- pause, resume, end, delete (BR10-BR12) ----

    [Fact]
    public async Task ABranchPausesAndResumesItsOwnOffer_ButNotOneTheCompanyPaused()
    {
        var w = await SeedAsync();
        var o = (await ApprovedBranchOfferAsync(w)).Offer;

        var paused = await w.Branch(w.Kochi).PauseAsync(o.Id, o.Version, w.UserId);
        Assert.Equal((OfferDisplayStatus.Paused, false), (paused!.Status, paused.Offer.PausedByCompany));
        var resumed = await w.Branch(w.Kochi).ResumeAsync(o.Id, paused.Offer.Version, w.UserId);
        Assert.Equal(OfferDisplayStatus.Active, resumed!.Status); // unchanged terms: no new approval

        var byCompany = await w.Company().PauseAsync(o.Id, resumed.Offer.Version, w.UserId);
        Assert.DoesNotContain(OfferAction.Resume, (await w.Branch(w.Kochi).GetAsync(o.Id))!.Actions);
        await Assert.ThrowsAsync<OfferForbiddenException>(() => w.Branch(w.Kochi).ResumeAsync(o.Id, byCompany!.Offer.Version, w.UserId));
        Assert.Equal(OfferDisplayStatus.Active, (await w.Company().ResumeAsync(o.Id, byCompany!.Offer.Version, w.UserId))!.Status);
    }

    [Fact]
    public async Task End_IsFinal_AndClosesAnOpenApproval()
    {
        var w = await SeedAsync();
        var pending = await PendingAsync(w);

        var ended = await w.Branch(w.Kochi).EndAsync(pending.Offer.Id, pending.Offer.Version, w.UserId);

        Assert.Equal(OfferDisplayStatus.Ended, ended!.Status);
        Assert.Empty(ended.Actions);
        Assert.Contains(pending.Offer.Id, w.Outbox.Closed);
        var v = ended.Offer.Version;
        Assert.Equal("status", await FieldAsync(() => w.Branch(w.Kochi).UpdateAsync(ended.Offer.Id, w.Input(), v, w.UserId)));
        Assert.Equal("status", await FieldAsync(() => w.Branch(w.Kochi).EndAsync(ended.Offer.Id, v, w.UserId)));
        Assert.Equal("status", await FieldAsync(() => w.Company().ApproveAsync(ended.Offer.Id, v, w.UserId)));
    }

    [Fact]
    public async Task Delete_OnlyANeverSubmittedDraft()
    {
        var w = await SeedAsync();
        var draft = await w.Branch(w.Kochi).CreateAsync(w.Input(), w.UserId);
        Assert.Equal("status", await FieldAsync(() => w.Branch(w.Kochi).EndAsync(draft.Offer.Id, draft.Offer.Version, w.UserId)));
        Assert.True(await w.Branch(w.Kochi).DeleteAsync(draft.Offer.Id, w.UserId));
        Assert.Null(await w.Company().GetAsync(draft.Offer.Id));

        var pending = await PendingAsync(w);
        Assert.Equal("status", await FieldAsync(() => w.Branch(w.Kochi).DeleteAsync(pending.Offer.Id, w.UserId)));
    }

    [Fact]
    public async Task AnOfferWhoseEndHasPassed_CanBeNeitherSubmittedNorApproved_AndReadsExpired()
    {
        var w = await SeedAsync();
        var draft = await w.Branch(w.Kochi).CreateAsync(w.Input("Late"), w.UserId);
        var pending = await PendingAsync(w);
        var company = await CompanyOfferAsync(w);
        w.Clock.At = new DateTimeOffset(2027, 1, 2, 18, 30, 0, TimeSpan.Zero); // exactly 3 Jan 00:00 in India: the end is exclusive

        Assert.Equal("endsAt", await FieldAsync(() => w.Branch(w.Kochi).SubmitAsync(draft.Offer.Id, draft.Offer.Version, w.UserId)));
        Assert.Equal("endsAt", await FieldAsync(() => w.Company().ApproveAsync(pending.Offer.Id, pending.Offer.Version, w.UserId)));
        Assert.Equal([OfferAction.Reject, OfferAction.Edit, OfferAction.End], (await w.Company().GetAsync(pending.Offer.Id))!.Actions);
        Assert.Equal(OfferDisplayStatus.Expired, (await w.Company().GetAsync(company.Offer.Id))!.Status);
    }

    // ---- who sees and changes what (AC13) ----

    [Fact]
    public async Task ABranch_CannotSeeOrChangeAnotherBranchsOffer()
    {
        var w = await SeedAsync();
        var o = (await PendingAsync(w)).Offer;
        var other = w.Branch(w.Thrissur);

        Assert.Null(await other.GetAsync(o.Id));
        Assert.Equal(0, (await other.ListAsync(new OfferQuery())).Total);
        Assert.Null(await other.UpdateAsync(o.Id, w.Input() with { Value = 99m }, o.Version, w.UserId));
        Assert.Null(await other.SubmitAsync(o.Id, o.Version, w.UserId));
        Assert.Null(await other.PauseAsync(o.Id, o.Version, w.UserId));
        Assert.Null(await other.EndAsync(o.Id, o.Version, w.UserId));
        Assert.False(await other.DeleteAsync(o.Id, w.UserId));
        Assert.Equal((OfferStatus.Pending, 10m), await w.Db().Offers.Where(x => x.Id == o.Id).Select(x => new ValueTuple<OfferStatus, decimal>(x.Status, x.Value)).SingleAsync());
    }

    [Fact]
    public async Task ABranch_ReadsTheCompanyOffersThatApplyToIt_ButCannotChangeThem()
    {
        var w = await SeedAsync();
        var all = await CompanyOfferAsync(w, w.Input("Everywhere"));
        var thrissurOnly = await CompanyOfferAsync(w, w.Input("Thrissur") with { AllBranches = false, BranchIds = [w.Thrissur] });
        await w.Company().CreateAsync(w.Input("Company draft"), w.UserId);

        Assert.Equal(["Everywhere"], (await w.Branch(w.Kochi).ListAsync(new OfferQuery())).Items.Select(i => i.Offer.Name));
        Assert.Null(await w.Branch(w.Kochi).GetAsync(thrissurOnly.Offer.Id));
        Assert.Empty((await w.Branch(w.Kochi).GetAsync(all.Offer.Id))!.Actions);
        await Assert.ThrowsAsync<OfferForbiddenException>(() => w.Branch(w.Kochi).PauseAsync(all.Offer.Id, all.Offer.Version, w.UserId));
    }

    [Fact]
    public async Task AMemberOfOneBranch_ActsForThatBranch_EvenWithACompanyRole()
    {
        var w = await SeedAsync();

        var draft = await w.LimitedMember(w.Kochi).CreateAsync(w.Input(), w.UserId);
        var pending = await w.LimitedMember(w.Kochi).SubmitAsync(draft.Offer.Id, draft.Offer.Version, w.UserId);

        Assert.Equal((w.Kochi, OfferDisplayStatus.Pending), (pending!.Offer.BranchId!.Value, pending.Status));
        await Assert.ThrowsAsync<OfferForbiddenException>(() => w.LimitedMember(w.Kochi).ApproveAsync(draft.Offer.Id, pending.Offer.Version, w.UserId)); // no self-approval
    }

    [Fact]
    public async Task ABranchUserWithoutManage_CannotCreate()
    {
        var w = await SeedAsync();
        await Assert.ThrowsAsync<OfferForbiddenException>(() => w.Branch(w.Kochi, "Offers.View").CreateAsync(w.Input(), w.UserId));
    }

    [Fact]
    public async Task AStaleVersion_IsRefused()
    {
        var w = await SeedAsync();
        var o = (await CompanyOfferAsync(w)).Offer;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => w.Company().PauseAsync(o.Id, o.Version + 1, w.UserId));
    }

    // ---- list ----

    [Fact]
    public async Task List_FiltersByTheDerivedStatus_AndCountsEveryStatus()
    {
        var w = await SeedAsync();
        await CompanyOfferAsync(w, w.Input("Now"));
        await CompanyOfferAsync(w, w.Input("Pongal") with { StartsAt = new(2027, 1, 10), EndsAt = new(2027, 1, 16) });
        await CompanyOfferAsync(w, w.Input("Later today") with { StartsAt = new(2026, 12, 28, 14, 1, 0) });
        await PendingAsync(w);

        var page = await w.Company().ListAsync(new OfferQuery(OfferDisplayStatus.Scheduled, PageSize: 1));

        Assert.Equal((2, 1), (page.Total, page.Items.Count));
        Assert.Equal((1, 2, 1), (page.Counts[OfferDisplayStatus.Active], page.Counts[OfferDisplayStatus.Scheduled], page.Counts[OfferDisplayStatus.Pending]));
        Assert.Equal("Pongal", Assert.Single((await w.Company().ListAsync(new OfferQuery(Search: "PONG"))).Items).Offer.Name);
        Assert.Equal(3, (await w.Company().ListAsync(new OfferQuery(BranchId: w.Thrissur))).Total); // the company offers, not Kochi's
    }

    // ---- terms ----

    [Fact]
    public async Task Create_RefusesTermsThatBreakARule_OnTheirField()
    {
        var w = await SeedAsync();
        var ok = w.Input();
        var amount = ok with { Kind = OfferKind.LineAmount, Value = 15m, Targets = [new(OfferTargetType.Product, w.Pc.ProductId, w.Pc.Id)] };
        var bill = ok with { Kind = OfferKind.BillAmount, Value = 100m, MinBillAmount = 2000m, Targets = [] };
        (string Field, OfferInput Input)[] bad =
        [
            ("name", ok with { Name = "  " }), ("value", ok with { Value = 0m }), ("value", ok with { Value = 100.01m }), ("value", amount with { Value = 1.005m }),
            ("maxDiscount", amount with { MaxDiscount = 5m }), ("maxDiscount", ok with { MaxDiscount = 0m }),
            ("minBillAmount", ok with { MinBillAmount = 10m }), ("minBillAmount", bill with { MinBillAmount = null }),
            ("endsAt", ok with { EndsAt = ok.StartsAt }), ("startsAt", ok with { StartsAt = DateTime.SpecifyKind(Start, DateTimeKind.Utc) }),
            ("weekdays", ok with { Weekdays = 0 }), ("windowEnd", ok with { WindowStart = new(17, 0) }), ("windowEnd", ok with { WindowStart = new(17, 0), WindowEnd = new(17, 0) }),
            ("priceLevels", ok with { PriceLevels = [] }), ("branchIds", ok with { AllBranches = false }), ("branchIds", ok with { AllBranches = false, BranchIds = [Guid.NewGuid()] }),
            ("targets", ok with { Targets = [] }), ("targets", ok with { Targets = [new(OfferTargetType.Product, Guid.NewGuid())] }), ("targets", ok with { Targets = [new(OfferTargetType.Category, w.Pc.ProductId)] }),
            ("targets", amount with { Targets = [new(OfferTargetType.Product, w.Pc.ProductId)] }), ("targets", amount with { Targets = [new(OfferTargetType.Category, CategoryId: w.CategoryId)] }),
            ("targets", ok with { Targets = [new(OfferTargetType.Product, w.Pc.ProductId, Guid.NewGuid())] }), ("targets", bill with { Targets = ok.Targets }),
        ];
        for (var i = 0; i < bad.Length; i++)
        {
            var field = await FieldAsync(() => w.Company().CreateAsync(bad[i].Input, w.UserId));
            Assert.True(bad[i].Field == field, $"case {i}: expected {bad[i].Field}, got {field}");
        }
        Assert.Equal("allowBelowCost", await FieldAsync(() => w.Branch(w.Kochi).CreateAsync(ok with { AllowBelowCost = true }, w.UserId))); // AC19b
        Assert.Equal(0, await w.Db().Offers.CountAsync());

        await w.Company().CreateAsync(amount, w.UserId);
        await w.Company().CreateAsync(bill with { AllowBelowCost = true }, w.UserId);
        await w.Company().CreateAsync(ok with { WindowStart = new(22, 0), WindowEnd = new(2, 0) }, w.UserId);
    }

    [Fact]
    public async Task EveryChange_IsAudited_WithBeforeAndAfter()
    {
        var w = await SeedAsync();
        var pending = await PendingAsync(w);
        await w.Company().RejectAsync(pending.Offer.Id, pending.Offer.Version, "Too high", w.UserId);

        await using var db = w.Db();
        var events = await db.AuditEvents.Where(e => e.TargetId == pending.Offer.Id).OrderBy(e => e.OccurredAt).ToListAsync();
        Assert.Equal([OfferAuditActions.Created, OfferAuditActions.Submitted, OfferAuditActions.Rejected], events.Select(e => e.Action));
        Assert.Null(events[0].Before);
        Assert.Contains("\"status\":\"Pending\"", events[2].Before);
        Assert.Contains("\"status\":\"Rejected\"", events[2].After);
        Assert.Equal("Too high", events[2].Reason);
    }
}
