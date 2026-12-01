using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Shipments;

/// <summary>
/// FI-D57 return leg and crates: the receiving branch opens a return shipment on the van of an arrived consignment (same van, driver copied, linked to
/// the outbound leg, one live return per leg), loads approved return requests on it through the normal flow, and the trip board shows it under the van;
/// crates out / back are counts set by the source until dispatch and by the destination once dispatched. 5 Box (50 pc) Main store -> BLR store.
/// </summary>
public class ReturnLegTests
{
    private static Task<string?> Field(Func<Task> act) => ShipmentWorld.FieldAsync(act);

    private sealed record Trip(ShipmentWorld W, Shipment Outbound, Guid ConsignmentId, Guid LineId, Guid LegId);

    private static async Task<Trip> DispatchedAsync(bool arrive = true)
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var (ready, _) = await w.ReadyAsync(boxes: 5m);
        var c = ready.Consignments.Single();
        await w.DispatchAsync(ready.Id);
        if (arrive)
        {
            await using var db = w.T.Db(w.Blr);
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).ArriveAsync(c.Id, w.UserId);
        }
        return new Trip(w, ready, c.Id, c.Lines.Single().Id, ready.Vehicles.Single().Id);
    }

    private static async Task<Shipment?> ReturnLegAsync(Trip t, Guid? branch = null, IEffectivePermissionService? permissions = null, string? key = null)
    {
        await using var db = t.W.T.Db(branch ?? t.W.Blr);
        return await new ShipmentService(db, permissions ?? ShipmentWorld.Everything()).CreateReturnLegAsync(t.ConsignmentId, key, t.W.UserId);
    }

    private static async Task<TResult> AtBlrAsync<TResult>(Trip t, Func<ShipmentService, Task<TResult>> op)
    {
        await using var db = t.W.T.Db(t.W.Blr);
        return await op(new ShipmentService(db, ShipmentWorld.Everything()));
    }

    [Fact]
    public async Task ReturnLeg_OnAnArrivedConsignment_UsesTheSameVan_CopiesTheDriver_AndIsOnePerLeg()
    {
        var t = await DispatchedAsync();

        var back = (await ReturnLegAsync(t, key: "rl-1"))!;
        Assert.Equal((t.W.L.BlrStore, (Guid?)t.W.Blr, ShipmentStatus.Draft, (Guid?)t.LegId), (back.SourceLocationId, back.BranchId, back.Status, back.ReturnOfShipmentVehicleId));
        var leg = back.Vehicles.Single();
        var outLeg = t.Outbound.Vehicles.Single();
        Assert.Equal((outLeg.VehicleId, outLeg.DriverName, outLeg.DriverPhone), (leg.VehicleId, leg.DriverName, leg.DriverPhone));
        Assert.Equal($"Return of {t.Outbound.ShipmentNo}", back.Notes);

        Assert.Equal(back.Id, (await ReturnLegAsync(t))!.Id);                 // opening it again answers the live return
        Assert.Equal(back.Id, (await ReturnLegAsync(t, key: "rl-1"))!.Id);    // replay
        await using var db = t.W.T.Db();
        Assert.Equal(1, await db.Shipments.CountAsync(s => s.ReturnOfShipmentVehicleId == t.LegId));
        Assert.Single(await db.AuditEvents.Where(e => e.Action == AuditActions.ShipmentReturnLegCreated).ToListAsync());
    }

    [Fact]
    public async Task ReturnLeg_NeedsArrival_AndAPlannerAtTheDestination()
    {
        var t = await DispatchedAsync(arrive: false);
        Assert.Equal("consignmentId", await Field(() => ReturnLegAsync(t)));

        await using (var db = t.W.T.Db(t.W.Blr))
            await new ConsignmentReceivingService(db, ShipmentWorld.Everything()).ArriveAsync(t.ConsignmentId, t.W.UserId);

        Assert.Null(await ReturnLegAsync(t, t.W.Main, FakeScopedPermissions.AtBranch(t.W.Main, "Shipments.Plan"))); // the source branch cannot
        Assert.Null(await ReturnLegAsync(t with { ConsignmentId = Guid.NewGuid() }));
        Assert.NotNull(await ReturnLegAsync(t, t.W.Blr, FakeScopedPermissions.AtBranch(t.W.Blr, "Shipments.Plan")));
    }

    [Fact]
    public async Task ReturnLeg_CarriesAnApprovedReturnRequest_BackToTheWarehouse_AndTheBoardKeepsTheVanOnTheRoad()
    {
        var t = await DispatchedAsync();
        var w = t.W;
        var r = await w.RecordAsync(t.ConsignmentId, t.LineId, accepted: 5m);         // BLR receives 50 pc
        await w.PostAsync(t.ConsignmentId, r!.Id);

        var back = (await ReturnLegAsync(t))!;
        var request = await w.ApprovedPenAsync(2m, source: w.L.BlrStore, destination: w.L.MainStore); // 2 Box back to Main
        var leg = back.Vehicles.Single().Id;
        var planned = await AtBlrAsync(t, s => s.AllocateAsync(back.Id, new AllocateShipmentInput(request.Lines.Single().Id, w.T.Box, 2m, null, leg), w.UserId));
        var c = planned!.Consignments.Single();
        await AtBlrAsync(t, s => s.LoadAsync(back.Id, c.Id, new LoadConsignmentInput([new LoadConsignmentLineInput(c.Lines.Single().Id, 2m)]), w.UserId));
        var gone = await AtBlrAsync(t, s => s.DispatchAsync(back.Id, new DispatchShipmentInput(null), w.UserId));
        Assert.Equal(ShipmentStatus.Dispatched, gone!.Status);
        Assert.Equal((30m, 20m), (await w.T.QohAsync(w.L.BlrStore), await w.T.QohAsync(w.L.Transit)));

        // Board (company view from Main): the van's outbound trip is done (arrived); the return leg keeps it on the road.
        await using (var db = w.T.Db(w.Main))
        {
            var board = Assert.IsAssignableFrom<IReadOnlyList<VehicleTripBoardItemDto>>(
                Assert.IsType<OkObjectResult>((await new VehicleTripsController(db, ShipmentWorld.Everything()).List(null, null)).Result).Value);
            var van = board.Single(v => v.VehicleId == t.Outbound.Vehicles.Single().VehicleId);
            Assert.Equal(VehicleTripsController.OnTrip, van.State);
            var ret = van.Active.Single(x => x.ShipmentId == back.Id);
            Assert.Equal(t.Outbound.ShipmentNo, ret.ReturnOfShipmentNo);
        }

        // The warehouse receives it like any consignment.
        var receipt = await w.RecordAsync(c.Id, c.Lines.Single().Id, accepted: 2m, branch: w.Main);
        await w.PostAsync(c.Id, receipt!.Id, branch: w.Main);
        Assert.Equal((70m, 0m), (await w.T.QohAsync(w.L.MainStore), await w.T.QohAsync(w.L.Transit)));
        await w.AssertReconciledAsync("return");
        await w.T.AssertInvariantsAsync("return");
    }

    [Fact]
    public async Task Crates_OutUntilDispatch_BackOnceDispatched_AtTheRightEnd()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var (ready, _) = await w.ReadyAsync(boxes: 5m);
        var c = ready.Consignments.Single();

        await using (var db = w.T.Db(w.Main))
        {
            var s = await new ShipmentService(db, ShipmentWorld.Everything()).SetCratesOutAsync(ready.Id, c.Id, 10, w.UserId);
            Assert.Equal(10, s!.Consignments.Single().CratesOut);
        }
        await using (var db = w.T.Db(w.Main))
            Assert.Equal("cratesOut", await Field(() => new ShipmentService(db, ShipmentWorld.Everything()).SetCratesOutAsync(ready.Id, c.Id, -1, w.UserId)));

        async Task<Consignment?> BackAsync(int? n, Guid branch, IEffectivePermissionService? p = null)
        {
            await using var db = w.T.Db(branch);
            return await new ConsignmentReceivingService(db, p ?? ShipmentWorld.Everything()).SetCratesBackAsync(c.Id, n, w.UserId);
        }

        Assert.Equal("cratesBack", await Field(() => BackAsync(8, w.Blr)));              // not dispatched yet
        await w.DispatchAsync(ready.Id);
        await using (var db = w.T.Db(w.Main))
            Assert.Equal("status", await Field(() => new ShipmentService(db, ShipmentWorld.Everything()).SetCratesOutAsync(ready.Id, c.Id, 12, w.UserId)));

        Assert.Null(await BackAsync(8, w.Main, FakeScopedPermissions.AtBranch(w.Main, "StockTransfers.Receive"))); // the source cannot
        Assert.Equal(8, (await BackAsync(8, w.Blr))!.CratesBack);

        await using (var db = w.T.Db(w.Main))
        {
            var row = Assert.IsType<PagedResult<TransitItemDto>>(Assert.IsType<OkObjectResult>(
                (await new TransitController(db, ShipmentWorld.Everything()).List("current", null, null)).Result).Value).Items.Single();
            Assert.Equal((10, 8), (row.CratesOut, row.CratesBack));
        }
    }

    [Fact]
    public async Task ReaderOfTheOutboundOnly_SeesTheVanAway_ButNotTheOtherBranchsReturn()
    {
        var t = await DispatchedAsync();
        var back = (await ReturnLegAsync(t))!;
        var mainOnly = FakeScopedPermissions.AtBranch(t.W.Main, "Shipments.View");

        await using (var db = t.W.T.Db(t.W.Main, new HashSet<Guid> { t.W.Main }))
        {
            var board = Assert.IsAssignableFrom<IReadOnlyList<VehicleTripBoardItemDto>>(
                Assert.IsType<OkObjectResult>((await new VehicleTripsController(db, mainOnly).List(null, null)).Result).Value);
            var van = board.Single(v => v.VehicleId == t.Outbound.Vehicles.Single().VehicleId);
            Assert.True(van.AwayOnReturn);
            Assert.Equal(VehicleTripsController.OnTrip, van.State);
            Assert.DoesNotContain(van.Active, x => x.ShipmentId == back.Id);              // no number, driver, stops of BLR's return
        }

        // The return's own reader sees the outbound only as "another branch's trip".
        await using (var db = t.W.T.Db(t.W.Blr, new HashSet<Guid> { t.W.Blr }))
        {
            var blrPlanner = FakeScopedPermissions.AtBranch(t.W.Blr, "Shipments.View");
            var result = await new ShipmentsController(new ShipmentService(db, blrPlanner), db, blrPlanner).Get(back.Id, default);
            var dto = Assert.IsType<ShipmentDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
            Assert.Equal("another branch's trip", dto.ReturnOf!.ShipmentNo);
            Assert.NotNull(dto.ReturnOf.VehicleLabel);
        }
    }
}
