using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// FI-D55 vehicle trip board: per vehicle, its legs on shipments whose source the caller reads (Shipments.View, source-location visibility, FI-D32),
/// plus the own-fleet vehicles available to the caller's branches that are idle. Read-only; shipment goods stay in the Transit location
/// (a van's own stock location is van-sales stock and is not shown here).
/// A leg is Loading before dispatch, OnTrip while one of its stops is in transit and not yet arrived, otherwise Completed.
/// </summary>
[ApiController]
[Route("api/v1/vehicle-trips")]
public class VehicleTripsController(SelloraDbContext db, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    public const string OnTrip = "OnTrip";
    public const string Loading = "Loading";
    public const string Idle = "Idle";
    public const string Completed = "Completed";

    private const int RecentPerVehicle = 5;
    private static readonly TimeSpan RecentWindow = TimeSpan.FromDays(30);
    private static readonly string[] States = ["onTrip", "loading", "idle"];

    [HttpGet]
    [Authorize(Policy = "Shipments.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<IReadOnlyList<VehicleTripBoardItemDto>>> List([FromQuery] string? state, [FromQuery] string? search, CancellationToken ct = default)
    {
        var which = string.IsNullOrWhiteSpace(state) ? null : States.FirstOrDefault(x => string.Equals(x, state.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(state) && which is null)
        {
            ModelState.AddModelError("state", "State must be onTrip, loading or idle.");
            return ValidationProblem(ModelState);
        }

        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Shipments.View", ct);
        var sources = visibility.ShipmentSourceIds();
        var now = DateTimeOffset.UtcNow;
        var since = now - RecentWindow;
        var open = new[] { ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch, ShipmentStatus.Dispatched, ShipmentStatus.PartiallyDelivered };

        // Projected in SQL: legs, and per stop only line / product counts (no line rows are loaded).
        var shipments = await Project(db.Shipments.AsNoTracking()
                .Where(s => sources.Contains(s.SourceLocationId) && s.Status != ShipmentStatus.Cancelled
                    && (open.Contains(s.Status) || (s.DispatchedAt != null && s.DispatchedAt >= since))))
            .ToListAsync(ct);

        // FI-D57: a return leg riding back on a visible outbound leg's van is listed only when the caller reads the return itself (the first query, by its
        // source); one the caller cannot read only marks the van "away on return" - no number, driver, stops or counts (FI-D32).
        var legIds = shipments.SelectMany(x => x.Legs).Select(l => l.Id).ToList();
        var loaded = shipments.Select(x => x.Id).ToHashSet();
        var awayLegs = new HashSet<Guid>();
        if (legIds.Count > 0)
        {
            var hidden = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
                .Where(s => s.ReturnOfShipmentVehicleId != null && legIds.Contains(s.ReturnOfShipmentVehicleId.Value) && !loaded.Contains(s.Id)
                    && (s.Status == ShipmentStatus.Draft || s.Status == ShipmentStatus.Loading || s.Status == ShipmentStatus.ReadyToDispatch
                        || s.Consignments.Any(c => c.Status == ConsignmentStatus.InTransit && c.ArrivedAt == null)))
                .Select(s => s.ReturnOfShipmentVehicleId!.Value).ToListAsync(ct);
            awayLegs.UnionWith(hidden);
        }
        var returnNos = await ShipmentReads.ReturnOfNumbersAsync(db, shipments.Where(x => x.ReturnOf != null).Select(x => x.Id), ct);
        var awayKeys = shipments.SelectMany(x => x.Legs).Where(l => awayLegs.Contains(l.Id))
            .Select(l => l.VehicleId is { } v ? v.ToString() : "ext:" + (l.ExternalVehicleNumber ?? "?").Trim().ToUpperInvariant()).ToHashSet();

        // Own-fleet vehicles the caller may see: central ones, and those assigned to a branch the caller reads shipments of.
        var companyId = db.CompanyContext.RequireCompanyId();
        var permitted = (await effectivePermissions.GetCurrentAsync(ct)).PermittedBranches("Shipments.View");
        var fleet = (await db.Vehicles.AsNoTracking().Where(v => v.CompanyId == companyId)
                .Select(v => new { v.Id, v.VehicleNumber, v.VehicleName, v.VehicleType, v.AssignedBranchId, v.IsActive }).ToListAsync(ct))
            .ToDictionary(v => v.Id);
        bool FleetVisible(Guid? branchId) => branchId is not { } b || (db.BranchContext.CanAccess(b) && (permitted is null || permitted.Contains(b)));

        var lookups = await ShipmentLookups.LoadAsync(db, ct);
        var groups = new Dictionary<string, (Guid? VehicleId, string Number, string? Name, string? Type, bool External, Guid? Branch, List<VehicleTripDto> Trips)>();

        foreach (var s in shipments)
        {
            foreach (var leg in s.Legs)
            {
                var stops = s.Stops.Where(c => c.ShipmentVehicleId == leg.Id).OrderBy(c => c.ConsignmentNo, StringComparer.Ordinal)
                    .Select(c => new VehicleTripStopDto(c.Id, c.ConsignmentNo, c.Status, lookups.Location(c.DestinationLocationId), lookups.Branch(c.DestinationBranchId),
                        c.ExpectedArrivalAt, c.ArrivedAt, ShipmentReads.IsLate(c.Status, c.ArrivedAt, c.ExpectedArrivalAt, now), c.LineCount, c.ProductCount, c.CratesOut, c.CratesBack))
                    .ToList();
                // FI-D58: send-back items on the van keep it on the road until the warehouse counts them.
                var legState = LegState(s.Status, stops, s.SendBacksInTransit > 0);
                var trip = new VehicleTripDto(leg.Id, s.Id, s.ShipmentNo, s.Status, legState, lookups.Location(s.SourceLocationId),
                    leg.DriverName, leg.DriverPhone, leg.SealNumber, s.PlannedDispatchDate, s.DispatchedAt, stops, s.ReturnOf is null ? null : returnNos.GetValueOrDefault(s.Id) ?? "", s.SendBackItems);

                string key;
                if (leg.VehicleId is { } vid && fleet.TryGetValue(vid, out var v))
                {
                    key = vid.ToString();
                    // A vehicle reached only through a visible leg keeps its number, but not the label of a branch the caller does not read.
                    if (!groups.ContainsKey(key)) groups[key] = (vid, v.VehicleNumber, v.VehicleName, v.VehicleType.ToString(), false, FleetVisible(v.AssignedBranchId) ? v.AssignedBranchId : null, []);
                }
                else
                {
                    var number = (leg.ExternalVehicleNumber ?? "?").Trim();
                    key = "ext:" + number.ToUpperInvariant();
                    if (!groups.ContainsKey(key)) groups[key] = (null, number, leg.ExternalDescription, null, true, null, []);
                }
                groups[key].Trips.Add(trip);
            }
        }

        foreach (var v in fleet.Values.Where(v => v.IsActive && FleetVisible(v.AssignedBranchId)))
        {
            var key = v.Id.ToString();
            if (!groups.ContainsKey(key)) groups[key] = (v.Id, v.VehicleNumber, v.VehicleName, v.VehicleType.ToString(), false, v.AssignedBranchId, []);
        }

        var items = groups.Select(g =>
        {
            var (vehicleId, number, name, type, external, branch, trips) = g.Value;
            var active = trips.Where(t => t.State != Completed)
                .OrderBy(t => t.State == OnTrip ? 0 : 1).ThenByDescending(t => t.DispatchedAt).ThenBy(t => t.ShipmentNo, StringComparer.Ordinal).ToList();
            var recent = trips.Where(t => t.State == Completed).OrderByDescending(t => t.DispatchedAt).Take(RecentPerVehicle).ToList();
            // A van loading its return at a branch is away from home: on the road too.
            var away = awayKeys.Contains(g.Key);
            var vehicleState = away || active.Any(t => t.State == OnTrip || t.ReturnOfShipmentNo is not null) ? OnTrip : active.Count > 0 ? Loading : Idle;
            return new VehicleTripBoardItemDto(g.Key, vehicleId, number, name, type, external, branch is null ? null : lookups.Branch(branch),
                vehicleState, active, recent, away);
        });

        if (which is not null) items = items.Where(i => string.Equals(i.State, which, StringComparison.OrdinalIgnoreCase));
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            items = items.Where(i => i.VehicleNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (i.VehicleName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || i.Active.Concat(i.Recent).Any(t => t.ShipmentNo.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (t.DriverName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                    || t.Stops.Any(st => st.ConsignmentNo.Contains(term, StringComparison.OrdinalIgnoreCase))));
        }

        return Ok(items
            .OrderBy(i => i.State == OnTrip ? 0 : i.State == Loading ? 1 : 2)
            .ThenBy(i => i.VehicleNumber, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    private sealed record TripLegRow(Guid Id, Guid? VehicleId, string? ExternalVehicleNumber, string? ExternalDescription, string? DriverName, string? DriverPhone, string? SealNumber);
    private sealed record TripStopRow(Guid Id, string ConsignmentNo, ConsignmentStatus Status, Guid DestinationLocationId, Guid? DestinationBranchId,
        DateTimeOffset? ExpectedArrivalAt, DateTimeOffset? ArrivedAt, Guid? ShipmentVehicleId, int LineCount, int ProductCount, int? CratesOut, int? CratesBack);
    private sealed record TripShipmentRow(Guid Id, string ShipmentNo, ShipmentStatus Status, Guid SourceLocationId, DateOnly? PlannedDispatchDate,
        DateTimeOffset? DispatchedAt, Guid? ReturnOf, List<TripLegRow> Legs, List<TripStopRow> Stops, int SendBacksInTransit, int SendBackItems);

    private static IQueryable<TripShipmentRow> Project(IQueryable<Shipment> query) => query
        .Select(s => new TripShipmentRow(s.Id, s.ShipmentNo, s.Status, s.SourceLocationId, s.PlannedDispatchDate, s.DispatchedAt, s.ReturnOfShipmentVehicleId,
            s.Vehicles.Select(v => new TripLegRow(v.Id, v.VehicleId, v.ExternalVehicleNumber, v.ExternalDescription, v.DriverName, v.DriverPhone, v.SealNumber)).ToList(),
            s.Consignments.Where(c => c.Status != ConsignmentStatus.Cancelled && c.ShipmentVehicleId != null)
                .Select(c => new TripStopRow(c.Id, c.ConsignmentNo, c.Status, c.DestinationLocationId, c.DestinationBranchId, c.ExpectedArrivalAt, c.ArrivedAt,
                    c.ShipmentVehicleId, c.Lines.Count(l => l.Status == ConsignmentLineStatus.Active),
                    c.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).Select(l => l.ProductId).Distinct().Count(), c.CratesOut, c.CratesBack)).ToList(),
            s.SendBacks.Count(b => b.Status == SendBackStatus.InTransit),
            s.SendBacks.Where(b => b.Status != SendBackStatus.Cancelled).SelectMany(b => b.Lines).Count()))
        .AsSplitQuery();

    internal static string LegState(ShipmentStatus shipment, IReadOnlyList<VehicleTripStopDto> stops, bool sendBacksOnBoard = false)
    {
        if (shipment is ShipmentStatus.Draft or ShipmentStatus.Loading or ShipmentStatus.ReadyToDispatch) return Loading;
        return sendBacksOnBoard || stops.Any(s => s.Status == ConsignmentStatus.InTransit && s.ArrivedAt is null) ? OnTrip : Completed;
    }
}

/// <summary>Leg labels for transit rows (vehicle master number or external number, driver, seal).</summary>
internal static class TripReads
{
    public static async Task<Dictionary<Guid, ConsignmentLegDto>> LegsAsync(SelloraDbContext db, IEnumerable<Guid> legIds, CancellationToken ct)
    {
        var ids = legIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var legs = await db.ShipmentVehicles.AsNoTracking().Where(v => ids.Contains(v.Id)).ToListAsync(ct);
        var masterIds = legs.Where(l => l.VehicleId != null).Select(l => l.VehicleId!.Value).Distinct().ToList();
        var masters = await db.Vehicles.AsNoTracking().Where(v => masterIds.Contains(v.Id))
            .Select(v => new { v.Id, v.VehicleNumber, v.VehicleName }).ToDictionaryAsync(v => v.Id, ct);
        return legs.ToDictionary(l => l.Id, l =>
        {
            var m = l.VehicleId is { } vid && masters.TryGetValue(vid, out var x) ? x : null;
            return new ConsignmentLegDto(m?.VehicleNumber ?? l.ExternalVehicleNumber, m?.VehicleName ?? l.ExternalDescription, l.DriverName, l.DriverPhone, l.SealNumber);
        });
    }
}
