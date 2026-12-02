using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Stock;
using Sellora.Domain.Notifications;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Payments;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.Branches;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>One or more hook points per event area (spec "Write side" hook table), run through the real services on EF InMemory with the publisher wired in.</summary>
public class NotificationHookTests
{
    private static readonly string[] OpsCodes =
    [
        "StockTransfers.View", "StockTransfers.Approve", "StockTransfers.ApproveRequest", "StockTransfers.Dispatch", "StockTransfers.Receive",
        "StockTransfers.ApproveReceipt", "StockTransfers.Resolve", "Shipments.View", "Shipments.Plan",
    ];

    private sealed class Ops(NotificationKit kit, UserCompanyMembership worker, params (User User, UserCompanyMembership M)[] members)
    {
        public NotificationKit Kit => kit;
        public UserCompanyMembership Worker => worker;
        public (User User, UserCompanyMembership M) A => members[0];
        public (User User, UserCompanyMembership M) B => members[1];
        // The publisher must share the DbContext of the service that raises the event (one scoped context per request in production).
        public NotificationPublisher PublisherOf(SelloraDbContext db, UserCompanyMembership m, Guid? branch = null) => new(db, NotificationKit.Context(m), BranchContext.Unrestricted(branch));
        public NotificationPublisher Direct(UserCompanyMembership m, Guid? branch = null) => kit.Publisher(m, BranchContext.Unrestricted(branch));
        public async Task<string[]> TypesAsync(UserCompanyMembership m, string? tab = null) =>
            (await kit.Reader(m).ListAsync(tab, 1, 100)).Items.OrderBy(i => i.PublishedAt).Select(i => i.Type).ToArray();
        public async Task<Dictionary<string, int>> PendingAsync(UserCompanyMembership m) =>
            (await kit.Reader(m).GetPendingActionsAsync()).Groups.ToDictionary(g => g.ActionType, g => g.Count);
    }

    // Two company-wide operators (A, B) holding every transfer / shipment permission, plus the fixture's own user as a member.
    private static async Task<Ops> OpsAsync(SelloraDbContext db, Guid fixtureUserId)
    {
        var kit = new NotificationKit(db);
        var a = kit.CompanyWide("ops-a", OpsCodes);
        var b = kit.CompanyWide("ops-b", OpsCodes);
        var worker = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = fixtureUserId, CompanyId = TestCompany.DefaultId, Status = MembershipStatus.Active, AccessScope = CompanyAccessScope.CompanyWide };
        db.UserCompanyMemberships.Add(worker);
        db.UserRoleAssignments.Add(Rbac.Assignment(worker, kit.CompanyRole("worker-role", OpsCodes)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Task.Delay(10);
        return new Ops(kit, worker, a, b);
    }

    // ------------------------------------------------------------------ transfers

    [Fact]
    public async Task Transfer_SubmitApproveCancel_OpensClosesAndRaisesFyi_ForEveryoneButTheActor()
    {
        var w = await TransferWorld.CreateAsync();
        await w.StockPenAsync(w.L.MainStore, 200m);
        var draft = await w.CreateTransferAsync(w.L.MainStore, w.L.BlrStore, [w.Pen(w.Box, 10m)]);
        await using var read = w.Db();
        var ops = await OpsAsync(read, w.W.UserId);

        // Submit as the fixture user: source-branch approvers get an Action item (AC1).
        await using (var db = w.Db(w.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.Worker, w.Main)).SubmitAsync(draft.Id, w.W.UserId);
        }
        Assert.Equal(1, (await ops.PendingAsync(ops.A.M))[NotificationActionTypes.TransferApprove]);
        Assert.Equal([NotificationTypes.TransferRequested], await ops.TypesAsync(ops.A.M));
        Assert.Empty(await ops.TypesAsync(ops.Worker)); // BR5: the actor is not notified of their own action

        // A approves: the action closes for B too, an FYI "approved" is raised, and the dispatch action opens (AC15).
        await using (var db = w.Db(w.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.A.M, w.Main)).ApproveAsync(draft.Id, ops.A.User.Id);
        }
        var pendingB = await ops.PendingAsync(ops.B.M);
        Assert.False(pendingB.ContainsKey(NotificationActionTypes.TransferApprove));
        Assert.Equal(1, pendingB[NotificationActionTypes.TransferDispatch]);
        Assert.Contains(NotificationTypes.TransferApproved, await ops.TypesAsync(ops.B.M));
        Assert.DoesNotContain(NotificationTypes.TransferApproved, await ops.TypesAsync(ops.A.M));

        // Cancel closes the dispatch action and tells everyone else.
        await using (var db = w.Db(w.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.A.M, w.Main)).CancelAsync(draft.Id, "changed plan", ops.A.User.Id);
        }
        Assert.Empty(await ops.PendingAsync(ops.B.M));
        Assert.Contains(NotificationTypes.TransferCancelled, await ops.TypesAsync(ops.B.M));
        Assert.Equal(0, await read.Notifications.CountAsync(n => n.IsOpen));
    }

    [Fact]
    public async Task Transfer_RepeatedSubmit_RaisesNoSecondNotification()
    {
        var w = await TransferWorld.CreateAsync();
        await w.StockPenAsync(w.L.MainStore, 200m);
        var draft = await w.CreateTransferAsync(w.L.MainStore, w.L.BlrStore, [w.Pen(w.Box, 10m)]);
        await using var read = w.Db();
        var ops = await OpsAsync(read, w.W.UserId);

        for (var i = 0; i < 2; i++)
        {
            await using var db = w.Db(w.Main);
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.Worker, w.Main)).SubmitAsync(draft.Id, w.W.UserId);
        }

        Assert.Equal(1, await read.Notifications.CountAsync()); // E6
    }

    [Fact]
    public async Task Transfer_SubmitWithSeparationOfDuties_ExcludesCreatorAndSubmitter()
    {
        var w = await TransferWorld.CreateAsync();
        await w.StockPenAsync(w.L.MainStore, 200m);
        await using (var db = w.Db()) { (await db.BusinessSettings.SingleAsync()).TransferApprovalSeparationOfDuties = true; await db.SaveChangesAsync(); }
        var draft = await w.CreateTransferAsync(w.L.MainStore, w.L.BlrStore, [w.Pen(w.Box, 10m)]);
        await using var read = w.Db();
        var ops = await OpsAsync(read, w.W.UserId);

        // The fixture user created and submitted it, but ops-b is the actor of the publish call here.
        await using (var db = w.Db(w.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.B.M, w.Main)).SubmitAsync(draft.Id, w.W.UserId);
        }

        var row = await read.Notifications.AsNoTracking().SingleAsync();
        Assert.Contains(w.W.UserId, row.ExcludedUserIds); // FI-D46 maker-checker
        Assert.Empty(await ops.TypesAsync(ops.Worker)); // holds Approve company-wide, still never sees it
        Assert.Equal([NotificationTypes.TransferRequested], await ops.TypesAsync(ops.A.M));
    }

    [Fact]
    public async Task Transfer_TwoLevelApproval_RoutesToDestinationFirstThenSource_ExcludingTheLevelOneApprover()
    {
        var w = await TransferWorld.CreateAsync();
        await w.StockPenAsync(w.L.MainStore, 200m);
        await using (var db = w.Db()) { (await db.BusinessSettings.SingleAsync()).TransferRequesterApprovalThreshold = 0m; await db.SaveChangesAsync(); }
        var draft = await w.CreateTransferAsync(w.L.MainStore, w.L.BlrStore, [w.Pen(w.Box, 10m)]);
        await using var read = w.Db();
        var ops = await OpsAsync(read, w.W.UserId);

        await using (var db = w.Db(w.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.Worker, w.Main)).SubmitAsync(draft.Id, w.W.UserId);
        }
        Assert.Equal(1, (await ops.PendingAsync(ops.A.M))[NotificationActionTypes.TransferApproveRequest]);
        var level1 = await read.Notifications.AsNoTracking().SingleAsync();
        Assert.Equal(w.Blr, level1.BranchId); // the requesting (destination) branch decides first

        await using (var db = w.Db(w.Blr))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.A.M, w.Blr)).RequesterApproveAsync(draft.Id, ops.A.User.Id);
        }

        var pending = await ops.PendingAsync(ops.B.M);
        Assert.False(pending.ContainsKey(NotificationActionTypes.TransferApproveRequest));
        Assert.Equal(1, pending[NotificationActionTypes.TransferApprove]);
        var level2 = await read.Notifications.AsNoTracking().SingleAsync(n => n.ActionType == NotificationActionTypes.TransferApprove);
        Assert.Contains(ops.A.User.Id, level2.ExcludedUserIds); // FI-D51: two different approvers
        Assert.Equal(w.Main, level2.BranchId);
    }

    [Fact]
    public async Task Transfer_Reject_ClosesApprovalAndRaisesAmberFyi()
    {
        var w = await TransferWorld.CreateAsync();
        await w.StockPenAsync(w.L.MainStore, 200m);
        var draft = await w.CreateTransferAsync(w.L.MainStore, w.L.BlrStore, [w.Pen(w.Box, 10m)], submit: true);
        await using var read = w.Db();
        var ops = await OpsAsync(read, w.W.UserId);
        await using (var db = w.Db(w.Main))
        {
            await ops.PublisherOf(db, ops.Worker, w.Main).PublishAsync(NotificationKit.Action(["StockTransfers.Approve"], [w.Main], draft.Id));
            await db.SaveChangesAsync();
        }

        await using (var db = w.Db(w.Main))
        {
            await new StockTransferService(db, TransferWorld.Everything(), ops.PublisherOf(db, ops.A.M, w.Main)).RejectAsync(draft.Id, "no stock", ops.A.User.Id);
        }

        var fyi = (await ops.Kit.Reader(ops.B.M).ListAsync(null, 1, 50)).Items.Single(i => i.Type == NotificationTypes.TransferRejected);
        Assert.Equal(NotificationPriorities.Warning, fyi.Priority);
        Assert.Empty(await ops.PendingAsync(ops.B.M));
    }

    // ------------------------------------------------------------------ shipments and consignments

    [Fact]
    public async Task Shipment_PlanLoadDispatch_RaisesFyis_AndClosesTheDispatchAction()
    {
        var sw = await ShipmentWorld.CreateAsync();
        await using var read = sw.T.Db();
        var ops = await OpsAsync(read, sw.UserId);

        await using (var db = sw.T.Db(sw.Main))
        {
            await new ShipmentService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.Worker, sw.Main))
                .CreateAsync(new CreateShipmentInput(sw.L.MainStore, TransportMode.Road, TransportVia.OwnFleet, null, null, null, null, "n", null), sw.UserId);
        }
        Assert.Contains(NotificationTypes.ShipmentPlanned, await ops.TypesAsync(ops.A.M));

        var (shipment, transfer) = await sw.ReadyAsync();
        await ops.Direct(ops.Worker, sw.Main).PublishAsync(NotificationKit.Action(["StockTransfers.Dispatch", "Shipments.Plan"], [sw.Main], transfer.Id, NotificationActionTypes.TransferDispatch));
        await read.SaveChangesAsync();
        Assert.Equal(1, (await ops.PendingAsync(ops.A.M))[NotificationActionTypes.TransferDispatch]);

        await using (var db = sw.T.Db(sw.Main))
        {
            await new ShipmentService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.Worker, sw.Main)).DispatchAsync(shipment.Id, new DispatchShipmentInput(null), sw.UserId);
        }

        Assert.Empty(await ops.PendingAsync(ops.A.M)); // the whole request left: nothing remains to dispatch
        Assert.Contains(NotificationTypes.ShipmentDispatched, await ops.TypesAsync(ops.A.M));
    }

    [Fact]
    public async Task Consignment_ArriveRecordPostDisposition_OpensClosesAndRaisesShortage()
    {
        var sw = await ShipmentWorld.CreateAsync();
        var (shipment, _) = await sw.ReadyAsync();
        await sw.DispatchAsync(shipment.Id);
        var consignment = (await sw.ReloadAsync(shipment.Id)).Consignments.Single();
        var lineId = consignment.Lines.Single().Id;
        await using var read = sw.T.Db();
        var ops = await OpsAsync(read, sw.UserId);

        await using (var db = sw.T.Db(sw.Blr))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.Worker, sw.Blr)).ArriveAsync(consignment.Id, sw.UserId);
        }
        Assert.Equal(1, (await ops.PendingAsync(ops.A.M))[NotificationActionTypes.ConsignmentReceive]);

        ConsignmentReceipt? receipt;
        await using (var db = sw.T.Db(sw.Blr))
        {
            receipt = await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.Worker, sw.Blr))
                .RecordAsync(consignment.Id, new RecordReceiptInput([new ReceiptLineInput(lineId, 3m, 2m, 0m, 0m)], "n", null), sw.UserId);
        }
        Assert.False((await ops.PendingAsync(ops.A.M)).ContainsKey(NotificationActionTypes.ConsignmentReceive));

        await using (var db = sw.T.Db(sw.Blr))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.Worker, sw.Blr)).PostAsync(consignment.Id, receipt!.Id, new PostReceiptInput(null), ops.A.User.Id);
        }
        Assert.Equal(1, (await ops.PendingAsync(ops.B.M))[NotificationActionTypes.ShortageResolve]); // Resolve is company-level: wide holders see it
        Assert.Contains(NotificationTypes.TransferPartiallyReceived, await ops.TypesAsync(ops.B.M));

        await using (var db = sw.T.Db(sw.Main))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.A.M, sw.Main))
                .DispositionAsync(consignment.Id, new RecordDispositionInput("lost", [new DispositionLineInput(lineId, DispositionBucket.Damaged, DispositionAction.WriteOff, 2m)], null), ops.A.User.Id);
        }
        Assert.False((await ops.PendingAsync(ops.B.M)).ContainsKey(NotificationActionTypes.ShortageResolve));
        Assert.Contains(NotificationTypes.TransferShortageWrittenOff, await ops.TypesAsync(ops.B.M));
    }

    [Fact]
    public async Task Consignment_ApprovalMode_RecordOpensApproval_RejectReopensReceive()
    {
        var sw = await ShipmentWorld.CreateAsync();
        await sw.SetPolicyAsync(ReceiptPostingMode.SupervisorApproval, true);
        var (shipment, _) = await sw.ReadyAsync();
        await sw.DispatchAsync(shipment.Id);
        var consignment = (await sw.ReloadAsync(shipment.Id)).Consignments.Single();
        var lineId = consignment.Lines.Single().Id;
        await using var read = sw.T.Db();
        var ops = await OpsAsync(read, sw.UserId);
        ConsignmentReceipt? receipt;
        await using (var db = sw.T.Db(sw.Blr))
        {
            receipt = await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.Worker, sw.Blr))
                .RecordAsync(consignment.Id, new RecordReceiptInput([new ReceiptLineInput(lineId, 5m, 0m, 0m, 0m)], "n", null), sw.UserId);
        }
        var row = await read.Notifications.AsNoTracking().SingleAsync(n => n.ActionType == NotificationActionTypes.ReceiptApprove);
        Assert.Contains(sw.UserId, row.ExcludedUserIds); // separation: the recorder cannot approve
        Assert.Equal(receipt!.Id, row.SubjectId);

        await using (var db = sw.T.Db(sw.Blr))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), ops.PublisherOf(db, ops.A.M, sw.Blr))
                .RejectAsync(consignment.Id, receipt.Id, new RejectReceiptInput("wrong count", null), ops.A.User.Id);
        }

        var pending = await ops.PendingAsync(ops.B.M);
        Assert.False(pending.ContainsKey(NotificationActionTypes.ReceiptApprove));
        Assert.Equal(1, pending[NotificationActionTypes.ConsignmentReceive]); // the receipt must be recorded again
        Assert.Contains(NotificationTypes.ReceiptRejected, await ops.TypesAsync(ops.B.M));
    }

    // ------------------------------------------------------------------ purchases

    [Fact]
    public async Task Purchase_PartialThenFullPayment_RaisesPartiallyPaidThenPaid_WithoutCost()
    {
        var w = await BranchWorld.CreateAsync();
        await using var read = w.Db();
        var kit = new NotificationKit(read);
        var viewer = kit.CompanyWide("buyer", "Purchase.View");
        var payer = kit.CompanyWide("payer", "Purchase.Pay");
        var salesOnly = kit.CompanyWide("sales", "Sales.View", "Sales.Receive");
        var worker = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = w.UserId, CompanyId = TestCompany.DefaultId, Status = MembershipStatus.Active, AccessScope = CompanyAccessScope.CompanyWide };
        read.UserCompanyMemberships.Add(worker);
        await read.SaveChangesAsync();
        read.ChangeTracker.Clear();
        await Task.Delay(10);

        PurchaseOrder purchase;
        await using (var db = w.Db())
        {
            purchase = await new PurchaseService(db, new ExchangeRateService(db), null, null, new NotificationPublisher(db, NotificationKit.Context(worker), TestCompany.Branch))
                .CreatePurchaseAsync(new CreatePurchaseInput(w.SupplierId, BranchWorld.Day, null, null, PaymentMethod.Cash, 0, [new PurchaseLineInput(w.ProductId, w.ProductUnitId, 10m, 10m, 0, 0)]), w.UserId);
        }
        var due = purchase.OriginalDueAmount;
        foreach (var amount in new[] { Math.Round(due / 2, 2), due - Math.Round(due / 2, 2) })
        {
            await using var db = w.Db();
            var current = await db.PurchaseOrders.AsNoTracking().SingleAsync(p => p.Id == purchase.Id);
            await new PurchaseService(db, new ExchangeRateService(db), null, null, new NotificationPublisher(db, NotificationKit.Context(worker), TestCompany.Branch))
                .AddPaymentAsync(purchase.Id, new AddPurchasePaymentInput(amount, PaymentMethod.Cash, current.OriginalDueAmount), w.UserId);
        }

        var types = (await kit.Reader(viewer.Membership).ListAsync(null, 1, 50)).Items.OrderBy(i => i.PublishedAt).Select(i => i.Type).ToArray();
        Assert.Equal([NotificationTypes.PurchaseCreated, NotificationTypes.PurchasePaymentPartial, NotificationTypes.PurchasePaymentPaid], types); // AC28
        Assert.Equal([NotificationTypes.PurchasePaymentPartial, NotificationTypes.PurchasePaymentPaid], (await kit.Reader(payer.Membership).ListAsync(null, 1, 50)).Items.OrderBy(i => i.PublishedAt).Select(i => i.Type).ToArray());
        Assert.Empty((await kit.Reader(salesOnly.Membership).ListAsync(null, 1, 50)).Items); // AC12
        var payloads = await read.Notifications.AsNoTracking().Select(n => n.Payload).ToListAsync();
        Assert.All(payloads, p => { Assert.DoesNotContain("unitCost", p, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("averageCost", p, StringComparison.OrdinalIgnoreCase); }); // NT-D52
    }

    // ------------------------------------------------------------------ pricing, tax, products

    [Fact]
    public async Task Pricing_SetPrice_RaisesOldToNew_ToSalesViewAndPriceHolders_NotPurchaseOnly()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, actor) = kit.CompanyWide("pricer", "Inventory.Price");
        var (_, salesBranch) = kit.BranchMember("cashier", ["Sales.View"], w.B1.Id);
        var (_, buyer) = kit.BranchMember("buyer", ["Purchase.View"], w.B1.Id);
        var unit = new Unit { Id = Guid.NewGuid(), Name = "Kilogram", ShortCode = "kg", MeasurementCategory = MeasurementCategory.Weight, DecimalPlaces = 3, StandardFactor = 1m };
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 5%", RatePercent = 5m };
        var product = new Product { Id = Guid.NewGuid(), Sku = "RICE-5", Name = "Basmati 5kg", BaseUnitId = unit.Id, BaseUnit = unit, TaxId = tax.Id, Tax = tax };
        var bag = TestProductUnits.Base(product, "5 kg bag");
        w.Db.AddRange(unit, tax, product);
        await w.Db.SaveChangesAsync();
        w.Db.ChangeTracker.Clear();
        await Task.Delay(10);

        var service = new PricingService(w.Db, kit.Publisher(actor));
        await service.SetPriceAsync(bag.Id, 120m, Guid.NewGuid());
        await service.SetPriceAsync(bag.Id, 125m, Guid.NewGuid());
        await service.SetPriceAsync(bag.Id, 125m, Guid.NewGuid()); // unchanged: no third item
        w.Db.ChangeTracker.Clear();

        var items = (await kit.Reader(salesBranch).ListAsync("masters", 1, 50)).Items.OrderBy(i => i.PublishedAt).ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal(NotificationTypes.PriceChanged, i.Type));
        Assert.Contains("\"old\":120", items[1].Payload); // AC10
        Assert.Contains("\"new\":125", items[1].Payload);
        Assert.Empty((await kit.Reader(buyer).ListAsync(null, 1, 50)).Items); // AC11
    }

    [Fact]
    public async Task TaxComponent_CreateUpdateAndDeactivate_AreMasterFyisForTaxHoldersOnly()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, actor) = kit.CompanyWide("admin", "Tax.Manage");
        var (_, viewer) = kit.CompanyWide("viewer", "Tax.View");
        var (_, other) = kit.CompanyWide("other", "Sales.View");
        var country = await TaxFixtures.EnsureCountryAsync(w.Db);
        await Task.Delay(10);

        var service = new TaxComponentService(w.Db, null, kit.Publisher(actor));
        var component = await service.CreateAsync(new UpsertTaxComponentInput(country.Id, "cgst", "Central GST", TaxComponentKind.Cgst, TaxCalculationMethod.Percent));
        await service.UpdateAsync(component.Id, new UpdateTaxComponentInput("cgst", "Central GST renamed", TaxComponentKind.Cgst, TaxCalculationMethod.Percent));
        await service.SetActiveAsync(component.Id, false);
        w.Db.ChangeTracker.Clear();

        Assert.Equal(
            new[] { NotificationTypes.TaxComponentCreated, NotificationTypes.TaxComponentUpdated, NotificationTypes.TaxComponentStatusChanged },
            (await kit.Reader(viewer).ListAsync("masters", 1, 50)).Items.OrderBy(i => i.PublishedAt).Select(i => i.Type).ToArray());
        Assert.Empty((await kit.Reader(other).ListAsync(null, 1, 50)).Items);
    }

    [Fact]
    public async Task Category_Create_RaisesMasterFyiToInventoryViewHolders()
    {
        var w = new RbacWorld();
        var kit = new NotificationKit(w.Db);
        var (_, actor) = kit.CompanyWide("admin", "Inventory.View");
        var (_, branchViewer) = kit.BranchMember("viewer", ["Inventory.View"], w.B1.Id); // NT-D47: any holder, incl. branch-level
        await Task.Delay(10);

        await new ProductCategoryService(w.Db, kit.Publisher(actor)).CreateCategoryAsync(new UpsertProductClassificationInput("GRO", "Grocery", 1, null));
        w.Db.ChangeTracker.Clear();

        Assert.Equal([NotificationTypes.CategoryCreated], (await kit.Reader(branchViewer).ListAsync(null, 1, 50)).Items.Select(i => i.Type).ToArray());
    }

    [Fact]
    public async Task Seeding_WithoutMembership_CreatesNoNotifications()
    {
        var w = new RbacWorld();
        var publisher = new NotificationPublisher(w.Db, new MembershipContext(), TestCompany.Branch);

        // The seeder / a migration / a backfill run services with no membership context (AC20).
        await new ProductCategoryService(w.Db, publisher).CreateCategoryAsync(new UpsertProductClassificationInput("SEED", "Seeded", 1, null));

        Assert.Equal(0, await w.Db.Notifications.CountAsync());
    }
}
