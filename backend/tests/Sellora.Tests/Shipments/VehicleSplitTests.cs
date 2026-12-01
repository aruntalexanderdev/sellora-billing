using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Shipments;

/// <summary>
/// FI-D56 one consignment per vehicle: a destination's request can be split across the shipment's vehicles (one consignment per destination per vehicle, plus at
/// most one unassigned), moved between vehicles with its reservation, and each consignment is loaded, dispatched and received on its own while the request
/// tracks the total. External-provider legs keep the fixture simple (own fleet has one eligible van). 1 Box = 10 pc; 100 pc of the Pen at the Main store.
/// </summary>
public class VehicleSplitTests
{
    private static Task<string?> Field(Func<Task> act) => ShipmentWorld.FieldAsync(act);

    private sealed record Plan(ShipmentWorld W, Guid ShipmentId, Guid TransferId, Guid RequestLineId, Guid Leg1, Guid Leg2);

    private static async Task<Plan> TwoVansAsync(decimal requestedBoxes = 10m)
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.ApprovedPenAsync(requestedBoxes);
        var s = await w.CreateShipmentAsync(via: TransportVia.ExternalProvider, provider: "Blue Dart");
        var leg1 = (await w.AddExternalVehicleAsync(s.Id, "KA01AA0001"))!.Vehicles.Single().Id;
        var leg2 = (await w.AddExternalVehicleAsync(s.Id, "KA01AA0002"))!.Vehicles.Single(v => v.Id != leg1).Id;
        return new Plan(w, s.Id, t.Id, t.Lines.Single().Id, leg1, leg2);
    }

    private static async Task<Shipment?> AllocateAsync(Plan p, decimal boxes, Guid? leg, string? key = null)
    {
        await using var db = p.W.T.Db(p.W.Main);
        return await new ShipmentService(db, ShipmentWorld.Everything())
            .AllocateAsync(p.ShipmentId, new AllocateShipmentInput(p.RequestLineId, p.W.T.Box, boxes, key, leg), p.W.UserId);
    }

    private static async Task<Shipment?> MoveAsync(Plan p, Guid lineId, Guid? leg, decimal boxes, string? key = null)
    {
        await using var db = p.W.T.Db(p.W.Main);
        return await new ShipmentService(db, ShipmentWorld.Everything()).MoveAllocationAsync(p.ShipmentId, lineId, new MoveAllocationInput(leg, boxes, key), p.W.UserId);
    }

    private static Consignment On(Shipment s, Guid? leg) => s.Consignments.Single(c => c.Status != ConsignmentStatus.Cancelled && c.ShipmentVehicleId == leg);
    private static ConsignmentLine ActiveLine(Consignment c) => c.Lines.Single(l => l.Status == ConsignmentLineStatus.Active);

    private static async Task AssertAsync(ShipmentWorld w, string step)
    {
        await w.AssertReconciledAsync(step);
        await w.T.AssertInvariantsAsync(step);
    }

    [Fact]
    public async Task TenBoxes_SplitFiveAndFive_AcrossTwoVans_GoesThroughDispatchAndReceiptPerVan()
    {
        var p = await TwoVansAsync();
        await AllocateAsync(p, 5m, p.Leg1);
        var s = (await AllocateAsync(p, 5m, p.Leg2))!;

        var c1 = On(s, p.Leg1);
        var c2 = On(s, p.Leg2);
        Assert.NotEqual(c1.ConsignmentNo, c2.ConsignmentNo);
        Assert.Equal(c1.DestinationLocationId, c2.DestinationLocationId);
        Assert.Equal((50m, 50m), (ActiveLine(c1).AllocatedBaseQty, ActiveLine(c2).AllocatedBaseQty));
        Assert.Equal(100m, await p.W.RequestAllocatedAsync(p.TransferId));      // the request tracks the total
        await AssertAsync(p.W, "split");

        await p.W.LoadAsync(p.ShipmentId, c1.Id, ActiveLine(c1).Id, 5m);
        Assert.Equal(ShipmentStatus.Loading, (await p.W.ReloadAsync(p.ShipmentId)).Status); // van_2 not loaded yet
        await p.W.LoadAsync(p.ShipmentId, c2.Id, ActiveLine(c2).Id, 5m);
        Assert.Equal(ShipmentStatus.ReadyToDispatch, (await p.W.ReloadAsync(p.ShipmentId)).Status);

        await p.W.DispatchAsync(p.ShipmentId);                                  // whole shipment at once
        Assert.Equal(100m, await p.W.T.QohAsync(p.W.L.Transit));
        Assert.Equal(100m, (await p.W.T.ReloadAsync(p.TransferId)).Lines.Single().DispatchedBaseQty);

        var r1 = await p.W.RecordAsync(c1.Id, ActiveLine(c1).Id, accepted: 5m);  // van_1 arrives first
        await p.W.PostAsync(c1.Id, r1!.Id);
        var after = await p.W.ReloadAsync(p.ShipmentId);
        Assert.Equal((ConsignmentStatus.Reconciled, ConsignmentStatus.InTransit), (On(after, p.Leg1).Status, On(after, p.Leg2).Status)); // fully posted, no discrepancy
        Assert.Equal((50m, 50m), (await p.W.T.QohAsync(p.W.L.BlrStore), await p.W.T.QohAsync(p.W.L.Transit)));

        var r2 = await p.W.RecordAsync(c2.Id, ActiveLine(c2).Id, accepted: 5m);
        await p.W.PostAsync(c2.Id, r2!.Id);
        Assert.Equal((100m, 0m), (await p.W.T.QohAsync(p.W.L.BlrStore), await p.W.T.QohAsync(p.W.L.Transit)));
        Assert.Equal(100m, (await p.W.T.ReloadAsync(p.TransferId)).Lines.Single().ReceivedBaseQty);
        await AssertAsync(p.W, "received");
    }

    [Fact]
    public async Task Allocate_SameVanTwice_GrowsTheSameLine_UnassignedIsItsOwnConsignment_AndAForeignLegIsRefused()
    {
        var p = await TwoVansAsync();
        await AllocateAsync(p, 3m, p.Leg1);
        var s = (await AllocateAsync(p, 2m, p.Leg1))!;
        Assert.Equal(50m, ActiveLine(On(s, p.Leg1)).AllocatedBaseQty);
        Assert.Single(s.Consignments);

        s = (await AllocateAsync(p, 1m, null))!;                                // no van: the destination's unassigned consignment
        Assert.Equal(2, s.Consignments.Count);
        Assert.Equal(10m, ActiveLine(On(s, null)).AllocatedBaseQty);

        Assert.Equal("shipmentVehicleId", await Field(() => AllocateAsync(p, 1m, Guid.NewGuid())));
        await AssertAsync(p.W, "allocate");
    }

    [Fact]
    public async Task Move_PartThenAll_ReservationFollows_RequestTotalUnchanged_AndEmptiedLineIsCancelled()
    {
        var p = await TwoVansAsync();
        var s = (await AllocateAsync(p, 10m, p.Leg1))!;
        var lineId = ActiveLine(On(s, p.Leg1)).Id;

        s = (await MoveAsync(p, lineId, p.Leg2, 4m))!;
        Assert.Equal((60m, 40m), (ActiveLine(On(s, p.Leg1)).AllocatedBaseQty, ActiveLine(On(s, p.Leg2)).AllocatedBaseQty));
        Assert.Equal(100m, await p.W.RequestAllocatedAsync(p.TransferId));
        await AssertAsync(p.W, "moved part");

        s = (await MoveAsync(p, lineId, p.Leg2, 6m))!;                          // the rest joins the same target line
        Assert.Empty(On(s, p.Leg1).Lines.Where(l => l.Status == ConsignmentLineStatus.Active));
        Assert.Equal(100m, ActiveLine(On(s, p.Leg2)).AllocatedBaseQty);
        Assert.Equal(100m, await p.W.RequestAllocatedAsync(p.TransferId));
        await AssertAsync(p.W, "moved all");

        await using var db = p.W.T.Db();
        Assert.Equal(2, await db.AuditEvents.CountAsync(e => e.Action == AuditActions.ShipmentAllocationMoved));
        Assert.Equal(1, await db.StockReservations.CountAsync(r => r.Status == StockReservationStatus.Active));
    }

    [Fact]
    public async Task Move_OnlyUnloadedQuantity_NotToTheSameVan_AndIsIdempotentByKey()
    {
        var p = await TwoVansAsync();
        var s = (await AllocateAsync(p, 10m, p.Leg1))!;
        var c1 = On(s, p.Leg1);
        var lineId = ActiveLine(c1).Id;
        await p.W.LoadAsync(p.ShipmentId, c1.Id, lineId, 7m);                   // 7 of 10 loaded

        Assert.Equal("quantity", await Field(() => MoveAsync(p, lineId, p.Leg2, 4m)));
        Assert.Equal("shipmentVehicleId", await Field(() => MoveAsync(p, lineId, p.Leg1, 1m)));
        Assert.Equal("quantity", await Field(() => MoveAsync(p, lineId, p.Leg2, 0m)));

        await MoveAsync(p, lineId, p.Leg2, 3m, key: "mv-1");
        s = (await MoveAsync(p, lineId, p.Leg2, 3m, key: "mv-1"))!;            // replay: no second move
        Assert.Equal((70m, 30m), (ActiveLine(On(s, p.Leg1)).AllocatedBaseQty, ActiveLine(On(s, p.Leg2)).AllocatedBaseQty));
        await AssertAsync(p.W, "move loaded");
    }

    [Fact]
    public async Task AssignVehicle_OntoAVanThatAlreadyCarriesTheDestination_IsRefused()
    {
        var p = await TwoVansAsync();
        await AllocateAsync(p, 4m, p.Leg1);
        var s = (await AllocateAsync(p, 4m, null))!;
        var unassigned = On(s, null);

        Assert.Equal("shipmentVehicleId", await Field(() => p.W.AssignAsync(p.ShipmentId, unassigned.Id, p.Leg1)));
        Assert.Equal("shipmentVehicleId", await Field(() => p.W.AssignAsync(p.ShipmentId, On(s, p.Leg1).Id, null)));
        s = (await p.W.AssignAsync(p.ShipmentId, unassigned.Id, p.Leg2))!;    // a free van is fine
        Assert.Equal(p.Leg2, s.Consignments.Single(c => c.Id == unassigned.Id).ShipmentVehicleId);
    }

    [Fact]
    public async Task Move_IsRefused_ForADeactivatedUnit_OrADeactivatedDestination_WhenItWouldOpenANewConsignment()
    {
        var p = await TwoVansAsync();
        var s = (await AllocateAsync(p, 10m, p.Leg1))!;
        var lineId = ActiveLine(On(s, p.Leg1)).Id;

        await using (var db = p.W.T.Db())
        {
            (await db.ProductUnits.SingleAsync(u => u.Id == p.W.T.Box)).IsActive = false;
            await db.SaveChangesAsync();
        }
        Assert.Equal("productUnitId", await Field(() => MoveAsync(p, lineId, p.Leg2, 2m)));

        await using (var db = p.W.T.Db())
        {
            (await db.ProductUnits.SingleAsync(u => u.Id == p.W.T.Box)).IsActive = true;
            (await db.StockLocations.SingleAsync(l => l.Id == p.W.L.BlrStore)).IsActive = false;
            await db.SaveChangesAsync();
        }
        Assert.NotNull(await Field(() => MoveAsync(p, lineId, p.Leg2, 2m)));
        Assert.Equal(100m, ActiveLine(On(await p.W.ReloadAsync(p.ShipmentId), p.Leg1)).AllocatedBaseQty); // nothing moved
        await AssertAsync(p.W, "refused moves");
    }

    [Fact]
    public async Task Move_KeepsTheSourceUnitSnapshot_AndItsKeyIsNotAnAllocateKey()
    {
        var p = await TwoVansAsync();
        await AllocateAsync(p, 10m, p.Leg1, key: "k-1");
        var s = (await p.W.ReloadAsync(p.ShipmentId));
        var source = ActiveLine(On(s, p.Leg1));

        s = (await MoveAsync(p, source.Id, p.Leg2, 4m, key: "k-1"))!;            // same key, different operation: a real move
        var moved = ActiveLine(On(s, p.Leg2));
        Assert.Equal((source.ProductUnitId, source.UnitId, source.UnitCode, source.ConversionFactorToBase, 40m),
            (moved.ProductUnitId, moved.UnitId, moved.UnitCode, moved.ConversionFactorToBase, moved.AllocatedBaseQty));
        await AssertAsync(p.W, "snapshot");
    }
}
