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
/// FI-D53..D55 vehicle tracking: the "arrived" marker (destination, InTransit only, idempotent, stamped by the first receipt too), expected arrival and
/// "late", seal number / driver edits until dispatch, the vehicle column and filter on Transit, and the vehicle trip board. Moves no stock.
/// </summary>
public class VehicleTrackingTests
{
    private static Task<string?> Field(Func<Task> act) => ShipmentWorld.FieldAsync(act);

    private static async Task<(ShipmentWorld W, Shipment Ready)> ReadyAsync()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var (ready, _) = await w.ReadyAsync(boxes: 5m);
        return (w, ready);
    }

    private static async Task<(ShipmentWorld W, Shipment S, Guid ConsignmentId, Guid LineId)> DispatchedAsync()
    {
        var (w, ready) = await ReadyAsync();
        var consignment = ready.Consignments.Single();
        await w.DispatchAsync(ready.Id);
        return (w, ready, consignment.Id, consignment.Lines.Single().Id);
    }

    private static async Task<Consignment?> ArriveAsync(ShipmentWorld w, Guid consignmentId, Guid? branch = null, IEffectivePermissionService? permissions = null)
    {
        await using var db = w.T.Db(branch ?? w.Blr);
        return await new ConsignmentReceivingService(db, permissions ?? ShipmentWorld.Everything()).ArriveAsync(consignmentId, w.UserId);
    }

    private static async Task<Shipment?> EtaAsync(ShipmentWorld w, Guid shipmentId, Guid consignmentId, DateTimeOffset? eta)
    {
        await using var db = w.T.Db(w.Main);
        return await new ShipmentService(db, ShipmentWorld.Everything()).SetExpectedArrivalAsync(shipmentId, consignmentId, eta, w.UserId);
    }

    private static async Task<Shipment?> UpdateLegAsync(ShipmentWorld w, Guid shipmentId, Guid legId, string? seal, IEffectivePermissionService? permissions = null, Guid? branch = null)
    {
        await using var db = w.T.Db(branch ?? w.Main);
        return await new ShipmentService(db, permissions ?? ShipmentWorld.Everything()).UpdateVehicleAsync(shipmentId, legId, new UpdateShipmentVehicleInput("New driver", "98765", seal), w.UserId);
    }

    private static async Task<Consignment> ConsignmentAsync(ShipmentWorld w, Guid id)
    {
        await using var db = w.T.Db();
        return await db.Consignments.AsNoTracking().SingleAsync(c => c.Id == id);
    }

    private static async Task<IReadOnlyList<VehicleTripBoardItemDto>> BoardAsync(ShipmentWorld w, Guid branch, IEffectivePermissionService permissions, string? state = null, string? search = null)
    {
        await using var db = w.T.Db(branch, new HashSet<Guid> { branch });
        var result = await new VehicleTripsController(db, permissions).List(state, search);
        return Assert.IsAssignableFrom<IReadOnlyList<VehicleTripBoardItemDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    private static async Task<IReadOnlyList<TransitItemDto>> TransitAsync(ShipmentWorld w, string view, string? vehicle = null, Guid? branch = null)
    {
        await using var db = w.T.Db(branch ?? w.Main);
        var result = await new TransitController(db, ShipmentWorld.Everything()).List(view, null, vehicle);
        return Assert.IsType<PagedResult<TransitItemDto>>(Assert.IsType<OkObjectResult>(result.Result).Value).Items;
    }

    private static async Task<string> CentralVanNumberAsync(ShipmentWorld w)
    {
        await using var db = w.T.Db();
        return await db.Vehicles.Where(v => v.StockLocationId == w.L.CentralVan).Select(v => v.VehicleNumber).SingleAsync();
    }

    // ---- arrived marker (FI-D53) ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Arrive_StampsAnInTransitConsignment_KeepsItsStatus_IsIdempotent_AndAudits()
    {
        var (w, _, consignmentId, _) = await DispatchedAsync();

        var arrived = await ArriveAsync(w, consignmentId);
        Assert.NotNull(arrived!.ArrivedAt);
        Assert.Equal((ConsignmentStatus.InTransit, (Guid?)w.UserId), (arrived.Status, arrived.ArrivedByUserId));

        var first = arrived.ArrivedAt;
        var again = await ArriveAsync(w, consignmentId);
        Assert.Equal(first, again!.ArrivedAt);                                       // replay keeps the first stamp

        await using var db = w.T.Db();
        Assert.Single(await db.AuditEvents.Where(e => e.Action == AuditActions.ConsignmentArrived).ToListAsync());
        Assert.Equal((0m, 50m), (await w.T.QohAsync(w.L.BlrStore), await w.T.QohAsync(w.L.Transit))); // no stock moved
    }

    [Fact]
    public async Task Arrive_BeforeDispatch_IsRefused_AndTheSourceBranchCannotMarkIt()
    {
        var (w, ready) = await ReadyAsync();
        var consignmentId = ready.Consignments.Single().Id;
        Assert.Equal("status", await Field(() => ArriveAsync(w, consignmentId)));

        await w.DispatchAsync(ready.Id);
        Assert.Null(await ArriveAsync(w, consignmentId, w.Main, FakeScopedPermissions.AtBranch(w.Main, "StockTransfers.Receive")));
        Assert.Null(await ArriveAsync(w, Guid.NewGuid()));
        Assert.NotNull(await ArriveAsync(w, consignmentId, w.Blr, FakeScopedPermissions.AtBranch(w.Blr, "StockTransfers.Receive")));
    }

    [Fact]
    public async Task FirstReceipt_StampsArrival_WhenNobodyMarkedIt()
    {
        var (w, _, consignmentId, lineId) = await DispatchedAsync();

        await w.RecordAsync(consignmentId, lineId, accepted: 2m);

        var c = await ConsignmentAsync(w, consignmentId);
        Assert.NotNull(c.ArrivedAt);
        Assert.Equal(w.UserId, c.ArrivedByUserId);
        Assert.Equal(ConsignmentStatus.PartiallyReceived, c.Status);
        Assert.Equal(c.ArrivedAt, (await ArriveAsync(w, consignmentId))!.ArrivedAt); // already arrived: unchanged, not refused
    }

    // ---- expected arrival (FI-D54) --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ExpectedArrival_CanBeSetBeforeAndDuringTransit_NotBeforeDispatch_NotAfterArrival()
    {
        var (w, ready) = await ReadyAsync();
        var consignmentId = ready.Consignments.Single().Id;
        var eta = DateTimeOffset.UtcNow.AddHours(6);

        var planned = await EtaAsync(w, ready.Id, consignmentId, eta);
        Assert.Equal(eta, planned!.Consignments.Single().ExpectedArrivalAt);

        await w.DispatchAsync(ready.Id);
        var delayed = await EtaAsync(w, ready.Id, consignmentId, eta.AddHours(2));     // report a delay en route
        Assert.Equal(eta.AddHours(2), delayed!.Consignments.Single().ExpectedArrivalAt);
        Assert.Equal("expectedArrivalAt", await Field(() => EtaAsync(w, ready.Id, consignmentId, DateTimeOffset.UtcNow.AddDays(-2))));

        await ArriveAsync(w, consignmentId);
        Assert.Equal("expectedArrivalAt", await Field(() => EtaAsync(w, ready.Id, consignmentId, null)));
    }

    [Fact]
    public async Task Late_IsInTransit_NotArrived_AndPastTheExpectedArrival()
    {
        var (w, ready) = await ReadyAsync();
        var consignmentId = ready.Consignments.Single().Id;
        await w.DispatchAsync(ready.Id);
        await EtaAsync(w, ready.Id, consignmentId, DateTimeOffset.UtcNow.AddSeconds(1));
        await Task.Delay(1100);

        var row = (await TransitAsync(w, "outgoing")).Single();
        Assert.True(row.Late);

        await ArriveAsync(w, consignmentId);
        row = (await TransitAsync(w, "outgoing")).Single();
        Assert.False(row.Late);
        Assert.NotNull(row.ArrivedAt);
    }

    // ---- seal / driver (FI-D54) ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Leg_SealAndDriver_AreEditableUntilDispatch_ThenFrozen()
    {
        var (w, ready) = await ReadyAsync();
        var legId = ready.Vehicles.Single().Id;

        var updated = await UpdateLegAsync(w, ready.Id, legId, " SEAL-0042 ");
        var leg = updated!.Vehicles.Single();
        Assert.Equal(("SEAL-0042", "New driver", "98765"), (leg.SealNumber, leg.DriverName, leg.DriverPhone));
        Assert.Equal(ShipmentStatus.ReadyToDispatch, updated.Status);                // editing the leg never changes readiness

        Assert.Equal("sealNumber", await Field(() => UpdateLegAsync(w, ready.Id, legId, new string('X', 41))));
        Assert.Equal("shipmentVehicleId", await Field(() => UpdateLegAsync(w, ready.Id, Guid.NewGuid(), "S")));

        // A loader (no Plan) can set the seal; a company-level Load holder is enough.
        Assert.NotNull(await UpdateLegAsync(w, ready.Id, legId, "SEAL-0043", LocationWorld.Company("Shipments.Load")));

        await w.DispatchAsync(ready.Id);
        Assert.Equal("status", await Field(() => UpdateLegAsync(w, ready.Id, legId, "SEAL-9")));
    }

    // ---- transit vehicle column (FI-D55) -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Transit_ShowsTheCarryingVehicle_AndFiltersByVehicleNumber()
    {
        var (w, ready) = await ReadyAsync();
        await UpdateLegAsync(w, ready.Id, ready.Vehicles.Single().Id, "SEAL-1");
        await w.DispatchAsync(ready.Id);
        var number = await CentralVanNumberAsync(w);

        var row = (await TransitAsync(w, "current")).Single();
        Assert.Equal((number, "New driver", "SEAL-1"), (row.Leg!.VehicleNumber, row.Leg.DriverName, row.Leg.SealNumber));

        Assert.Single(await TransitAsync(w, "current", number[..Math.Min(4, number.Length)].ToLowerInvariant()));
        Assert.Empty(await TransitAsync(w, "current", "NO-SUCH-VAN"));
        Assert.Single(await TransitAsync(w, "incoming", number, w.Blr));             // the receiving branch sees the vehicle too
    }

    // ---- trip board (FI-D55) --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TripBoard_FollowsTheLeg_LoadingThenOnTripThenRecent_AndListsIdleFleet()
    {
        var (w, ready) = await ReadyAsync();
        var consignmentId = ready.Consignments.Single().Id;
        var number = await CentralVanNumberAsync(w);
        var company = ShipmentWorld.Everything();

        var board = await BoardAsync(w, w.Main, company);
        var van = board.Single(v => v.VehicleNumber == number);
        Assert.Equal(VehicleTripsController.Loading, van.State);
        Assert.Equal(ready.ShipmentNo, van.Active.Single().ShipmentNo);
        Assert.Equal((1, 1), (van.Active.Single().Stops.Single().LineCount, van.Active.Single().Stops.Single().ProductCount));
        Assert.DoesNotContain(board, v => v.AssignedBranch?.Id == w.Blr);           // Main-only reader: no BLR fleet

        await w.DispatchAsync(ready.Id);
        van = (await BoardAsync(w, w.Main, company, state: "onTrip")).Single();
        Assert.Equal(VehicleTripsController.OnTrip, van.Active.Single().State);

        await ArriveAsync(w, consignmentId);
        van = (await BoardAsync(w, w.Main, company)).Single(v => v.VehicleNumber == number);
        Assert.Equal(VehicleTripsController.Idle, van.State);
        Assert.Empty(van.Active);
        Assert.Equal(ready.ShipmentNo, van.Recent.Single().ShipmentNo);
        Assert.NotNull(van.Recent.Single().Stops.Single().ArrivedAt);

        Assert.Single(await BoardAsync(w, w.Main, company, search: ready.ShipmentNo));
        Assert.Equal("state", ((ValidationProblemDetails)((ObjectResult)(await new VehicleTripsController(w.T.Db(w.Main), company).List("parked", null)).Result!).Value!).Errors.Keys.Single());
    }

    [Fact]
    public async Task TripBoard_AnotherBranch_DoesNotSeeTheSourceBranchsTrips()
    {
        var (w, ready) = await ReadyAsync();
        var number = await CentralVanNumberAsync(w);

        var blr = await BoardAsync(w, w.Blr, FakeScopedPermissions.AtBranch(w.Blr, "Shipments.View"));
        Assert.DoesNotContain(blr, v => v.Active.Any(t => t.ShipmentId == ready.Id));
        Assert.All(blr, v => Assert.True(v.AssignedBranch is null || v.AssignedBranch.Id == w.Blr)); // central + own-branch fleet only
        Assert.Contains(blr, v => v.AssignedBranch?.Id == w.Blr && v.State == VehicleTripsController.Idle); // own van, idle

        var main = await BoardAsync(w, w.Main, FakeScopedPermissions.AtBranch(w.Main, "Shipments.View"));
        Assert.Contains(main, v => v.VehicleNumber == number && v.Active.Any(t => t.ShipmentId == ready.Id));
    }

    // ---- review follow-ups -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Leg_BranchLoaderAtTheSource_CanEdit_ButAnotherBranch_CannotAndAnUnchangedSave_WritesNoAudit()
    {
        var (w, ready) = await ReadyAsync();
        var legId = ready.Vehicles.Single().Id;

        Assert.NotNull(await UpdateLegAsync(w, ready.Id, legId, "S-1", FakeScopedPermissions.AtBranch(w.Main, "Shipments.Load"), w.Main));
        Assert.NotNull(await Field(() => UpdateLegAsync(w, ready.Id, legId, "S-2", FakeScopedPermissions.AtBranch(w.Blr, "Shipments.Load"), w.Blr)));

        await UpdateLegAsync(w, ready.Id, legId, "S-1");                              // same driver, phone and seal: no-op
        await using var db = w.T.Db();
        Assert.Single(await db.AuditEvents.Where(e => e.Action == AuditActions.ShipmentVehicleUpdated).ToListAsync());
    }

    [Fact]
    public async Task ExpectedArrival_InThePast_OrOnACancelledShipment_IsRefused()
    {
        var (w, ready) = await ReadyAsync();
        var consignmentId = ready.Consignments.Single().Id;
        Assert.Equal("expectedArrivalAt", await Field(() => EtaAsync(w, ready.Id, consignmentId, DateTimeOffset.UtcNow.AddHours(-1))));

        await w.CancelAsync(ready.Id);
        Assert.Equal("status", await Field(() => EtaAsync(w, ready.Id, consignmentId, DateTimeOffset.UtcNow.AddHours(3))));
    }

    [Fact]
    public async Task AutoStampedArrival_IsAudited_AndArriveAfterwards_IsANoOp()
    {
        var (w, _, consignmentId, lineId) = await DispatchedAsync();
        await w.RecordAsync(consignmentId, lineId, accepted: 5m);                     // stamps arrival (and fully accounts the line)

        var stamped = (await ConsignmentAsync(w, consignmentId)).ArrivedAt;
        Assert.Equal(stamped, (await ArriveAsync(w, consignmentId))!.ArrivedAt);
        await using var db = w.T.Db();
        Assert.Single(await db.AuditEvents.Where(e => e.Action == AuditActions.ConsignmentArrived).ToListAsync());
    }

    [Fact]
    public async Task Transit_VehicleFilter_MatchesAnExternalVehicleNumber()
    {
        var w = await ShipmentWorld.CreateAsync(100m);
        var t = await w.ApprovedPenAsync(5m);
        var s = await w.CreateShipmentAsync(via: TransportVia.ExternalProvider, provider: "Blue Dart");
        await w.AllocateAsync(s.Id, t.Lines.Single().Id, w.T.Box, 5m);
        var leg = (await w.AddExternalVehicleAsync(s.Id, "KA05XY9876"))!.Vehicles.Single().Id;
        var c = (await w.ReloadAsync(s.Id)).Consignments.Single();
        await w.AssignAsync(s.Id, c.Id, leg);
        await w.LoadAsync(s.Id, c.Id, c.Lines.Single().Id, 5m);
        await w.DispatchAsync(s.Id);

        Assert.Equal("KA05XY9876", (await TransitAsync(w, "current", "xy98")).Single().Leg!.VehicleNumber);
        Assert.Empty(await TransitAsync(w, "current", "KA01"));
    }
}
