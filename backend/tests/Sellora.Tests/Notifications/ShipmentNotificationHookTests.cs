using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Shipment vehicle assignment / load and FI-D58 send-back hook points (spec event catalogue), through the real services on EF InMemory with the publisher wired in.</summary>
public class ShipmentNotificationHookTests
{
    private static readonly string[] Codes = ["StockTransfers.View", "StockTransfers.Receive", "Shipments.View", "Shipments.Plan"];

    private sealed record Ops(ShipmentWorld W, NotificationKit Kit, UserCompanyMembership Worker, UserCompanyMembership Source, UserCompanyMembership Destination, UserCompanyMembership Unrelated)
    {
        public NotificationPublisher PublisherOf(SelloraDbContext db, Guid? branch) => new(db, NotificationKit.Context(Worker), BranchContext.Unrestricted(branch));
        public async Task<string[]> TypesAsync(UserCompanyMembership m) => (await Kit.Reader(m).ListAsync(null, 1, 100)).Items.OrderBy(i => i.PublishedAt).Select(i => i.Type).ToArray();
        public async Task<Dictionary<string, int>> PendingAsync(UserCompanyMembership m) => (await Kit.Reader(m).GetPendingActionsAsync()).Groups.ToDictionary(g => g.ActionType, g => g.Count);
    }

    private static async Task<Ops> NewAsync()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var read = w.T.Db(); // lives for the whole test: the reader uses the kit context
        var kit = new NotificationKit(read);
        var source = kit.BranchMember("source-ops", Codes, w.Main).Membership;
        var destination = kit.BranchMember("dest-ops", Codes, w.Blr).Membership;
        var unrelated = kit.BranchMember("elsewhere", ["Sales.View"], w.Main).Membership;
        var worker = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = w.UserId, CompanyId = TestCompany.DefaultId, Status = MembershipStatus.Active, AccessScope = CompanyAccessScope.CompanyWide };
        read.UserCompanyMemberships.Add(worker);
        read.UserRoleAssignments.Add(Rbac.Assignment(worker, kit.CompanyRole("worker-role", Codes)));
        await read.SaveChangesAsync();
        read.ChangeTracker.Clear();
        await Task.Delay(10);
        return new Ops(w, kit, worker, source, destination, unrelated);
    }

    [Fact]
    public async Task AssignVehicleThenLoad_RaiseVehicleAssignedAndLoadedFyis_AndOnlyTheFirstLoadedIsDeduplicated()
    {
        var o = await NewAsync();
        var w = o.W;
        var t = await w.ApprovedPenAsync(5m);
        var shipment = await w.CreateShipmentAsync();
        await w.AllocateAsync(shipment.Id, t.Lines.Single().Id, w.T.Box, 5m);
        Guid vehicleId;
        await using (var db = w.T.Db()) vehicleId = await db.Vehicles.Where(v => v.StockLocationId == w.L.CentralVan).Select(v => v.Id).SingleAsync();
        var leg = (await w.AddOwnVehicleAsync(shipment.Id, vehicleId))!.Vehicles.Single().Id;
        var consignment = (await w.ReloadAsync(shipment.Id)).Consignments.Single();

        await using (var db = w.T.Db(w.Main)) await new ShipmentService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Main)).AssignVehicleAsync(shipment.Id, consignment.Id, leg, w.UserId);
        await using (var db = w.T.Db(w.Main))
        {
            await new ShipmentService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Main))
                .LoadAsync(shipment.Id, consignment.Id, new LoadConsignmentInput([new LoadConsignmentLineInput(consignment.Lines.Single().Id, 5m)], null), w.UserId);
        }

        Assert.Equal([NotificationTypes.ShipmentVehicleAssigned, NotificationTypes.ConsignmentLoaded], await o.TypesAsync(o.Source));
        Assert.Equal([NotificationTypes.ShipmentVehicleAssigned, NotificationTypes.ConsignmentLoaded], await o.TypesAsync(o.Destination)); // both ends of the consignment
        Assert.Empty(await o.TypesAsync(o.Unrelated));
    }

    private sealed record Delivered(Guid ConsignmentId, Guid LineId);

    private static async Task<Delivered> DeliveredAsync(ShipmentWorld w)
    {
        var (ready, _) = await w.ReadyAsync(boxes: 5m);
        var c = ready.Consignments.Single();
        await w.DispatchAsync(ready.Id);
        var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 3m, damaged: 1m, rejected: 1m);
        await w.PostAsync(c.Id, receipt!.Id);
        return new Delivered(c.Id, c.Lines.Single().Id);
    }

    [Fact]
    public async Task SendBack_CreateReceiveAndCancel_OpenAndCloseTheReceiveAction_AndRaiseFyis()
    {
        var o = await NewAsync();
        var w = o.W;
        var d = await DeliveredAsync(w);

        ConsignmentSendBack created;
        await using (var db = w.T.Db(w.Blr))
        {
            created = (await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Blr))
                .CreateSendBackAsync(d.ConsignmentId, new CreateSendBackInput([new SendBackLineInput(d.LineId, DispositionBucket.Damaged, 1m)], "broken seal", null), w.UserId))!;
        }
        Assert.Equal(NotificationActionTypes.SendBackReceive, Assert.Single(await o.PendingAsync(o.Source)).Key); // the warehouse must count it
        Assert.Empty(await o.PendingAsync(o.Unrelated));
        Assert.Contains(NotificationTypes.SendBackCreated, await o.TypesAsync(o.Source));
        Assert.Contains(NotificationTypes.SendBackCreated, await o.TypesAsync(o.Destination));

        await using (var db = w.T.Db(w.Blr)) await new ShipmentService(db, ShipmentWorld.Everything()).DispatchAsync(created.ReturnShipmentId, new DispatchShipmentInput(null), w.UserId);
        await using (var db = w.T.Db(w.Main))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Main))
                .ReceiveSendBackAsync(created.Id, new ReceiveSendBackInput(created.Lines.Select(l => new ReceiveSendBackLineInput(l.Id, 1m)).ToList()), w.UserId);
        }
        Assert.DoesNotContain(NotificationActionTypes.SendBackReceive, (await o.PendingAsync(o.Source)).Keys); // AC15: the action closed
        Assert.Contains(NotificationTypes.SendBackReceived, await o.TypesAsync(o.Destination));
    }

    [Fact]
    public async Task SendBack_CountedAtTheWarehouse_ClosesTheConsignmentShortageAction()
    {
        var o = await NewAsync();
        var w = o.W;
        var d = await DeliveredAsync(w);

        // The shortage action as posting a short receipt raises it (audience: both ends of the consignment).
        await using (var db = w.T.Db(w.Main))
        {
            var consignment = await db.Consignments.AsNoTracking().SingleAsync(c => c.Id == d.ConsignmentId);
            var shipment = await db.Shipments.AsNoTracking().SingleAsync(s => s.Id == consignment.ShipmentId);
            await o.PublisherOf(db, w.Main).PublishEventAsync(NotificationHooks.Action(NotificationTypes.TransferShortage, NotificationCategories.Stock,
                NotificationActionTypes.ShortageResolve, ["StockTransfers.View"], [shipment.BranchId, consignment.DestinationBranchId], consignment.DestinationBranchId,
                NotificationHooks.ConsignmentDoc(consignment), NotificationDocumentTypes.Consignment, consignment.Id, NotificationHooks.ConsignmentPayload(shipment, consignment), warning: true), CancellationToken.None);
            await db.SaveChangesAsync();
        }
        Assert.Contains(NotificationActionTypes.ShortageResolve, (await o.PendingAsync(o.Source)).Keys);

        ConsignmentSendBack created;
        await using (var db = w.T.Db(w.Blr))
        {
            created = (await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Blr))
                .CreateSendBackAsync(d.ConsignmentId, new CreateSendBackInput([new SendBackLineInput(d.LineId, DispositionBucket.Rejected, 1m)], "wrong flavour", null), w.UserId))!;
        }
        Assert.Contains(NotificationActionTypes.ShortageResolve, (await o.PendingAsync(o.Source)).Keys); // only earmarked, nothing resolved yet

        await using (var db = w.T.Db(w.Blr)) await new ShipmentService(db, ShipmentWorld.Everything()).DispatchAsync(created.ReturnShipmentId, new DispatchShipmentInput(null), w.UserId);
        await using (var db = w.T.Db(w.Main))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Main))
                .ReceiveSendBackAsync(created.Id, new ReceiveSendBackInput(created.Lines.Select(l => new ReceiveSendBackLineInput(l.Id, 1m)).ToList()), w.UserId);
        }

        Assert.Empty(await o.PendingAsync(o.Source)); // the counted send-back is a Return-to-source disposition: the shortage is resolved
        Assert.Empty(await o.PendingAsync(o.Destination));
    }

    [Fact]
    public async Task SendBack_Cancel_ClosesTheReceiveAction_AndRaisesCancelledFyi()
    {
        var o = await NewAsync();
        var w = o.W;
        var d = await DeliveredAsync(w);
        ConsignmentSendBack created;
        await using (var db = w.T.Db(w.Blr))
        {
            created = (await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Blr))
                .CreateSendBackAsync(d.ConsignmentId, new CreateSendBackInput([new SendBackLineInput(d.LineId, DispositionBucket.Damaged, 1m)], "oops", null), w.UserId))!;
        }
        Assert.Equal(1, (await o.PendingAsync(o.Source))[NotificationActionTypes.SendBackReceive]);

        await using (var db = w.T.Db(w.Blr))
        {
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything(), o.PublisherOf(db, w.Blr)).CancelSendBackAsync(created.Id, w.UserId);
        }

        Assert.Empty(await o.PendingAsync(o.Source));
        Assert.Contains(NotificationTypes.SendBackCancelled, await o.TypesAsync(o.Source));
    }
}
