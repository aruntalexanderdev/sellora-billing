using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Validation;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// FI-D58 send-backs: damaged / rejected goods riding back to the warehouse on the van's return trip. A caller sees a send-back when it reads the warehouse it
/// returns to ("returning": it counts it) or the branch that sent it ("sending") - FI-D32 location visibility over Shipments.View / Receive / StockTransfers.View.
/// Writes: cancel (the sending branch's Receive, Planned only) and receive (the warehouse's Receive, InTransit). Rules live in IConsignmentReceivingService.
/// </summary>
[ApiController]
[Route("api/v1/send-backs")]
public class SendBacksController(SelloraDbContext db, IEffectivePermissionService effectivePermissions, IConsignmentReceivingService receiving) : ControllerBase
{
    private static readonly string[] Views = ["returning", "sending", "all"];

    [HttpGet]
    [Authorize(Policy = "Shipments.View|StockTransfers.Receive|StockTransfers.View")]
    [CompanyScopeRead(Permission = "Shipments.View")]
    public async Task<ActionResult<IReadOnlyList<SendBackDto>>> List(
        [FromQuery] string? view, [FromQuery] SendBackStatus? status, [FromQuery] Guid? returnShipmentId, CancellationToken ct = default)
    {
        var which = string.IsNullOrWhiteSpace(view) ? "all" : view.Trim().ToLowerInvariant();
        if (!Views.Contains(which))
        {
            ModelState.AddModelError("view", "View must be returning, sending or all.");
            return ValidationProblem(ModelState);
        }
        var items = await SendBackReads.LoadAsync(db, effectivePermissions, q =>
        {
            if (status is { } s) q = q.Where(b => b.Status == s);
            if (returnShipmentId is { } r) q = q.Where(b => b.ReturnShipmentId == r);
            return q;
        }, ct);
        return Ok(which == "all" ? items : items.Where(i => i.Direction == which).ToList());
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "Shipments.View|StockTransfers.Receive|StockTransfers.View")]
    public async Task<ActionResult<SendBackDto>> Get(Guid id, CancellationToken ct)
    {
        var dto = (await SendBackReads.LoadAsync(db, effectivePermissions, q => q.Where(b => b.Id == id), ct)).SingleOrDefault();
        return dto is null ? NotFound() : Ok(dto);
    }

    /// <summary>The warehouse counts what came back; the count is booked Transit → warehouse, a shortfall stays open. Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/receive")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public async Task<ActionResult<SendBackDto>> Receive(Guid id, ReceiveSendBackRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var input = new ReceiveSendBackInput(request.Lines.Select(l => new ReceiveSendBackLineInput(l.SendBackLineId!.Value, l.ReceivedQuantity)).ToList(), key);
        return await RunAsync(id, () => receiving.ReceiveSendBackAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct), ct);
    }

    /// <summary>The sending branch takes a send-back off the van before it leaves; the goods are open again.</summary>
    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public Task<ActionResult<SendBackDto>> Cancel(Guid id, CancellationToken ct) =>
        RunAsync(id, () => receiving.CancelSendBackAsync(id, UserId(), HttpContext.TraceIdentifier, ct), ct);

    private async Task<ActionResult<SendBackDto>> RunAsync(Guid id, Func<Task<ConsignmentSendBack?>> op, CancellationToken ct)
    {
        try
        {
            if (await op() is null) return NotFound();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        var dto = (await SendBackReads.LoadAsync(db, effectivePermissions, q => q.Where(b => b.Id == id), ct)).SingleOrDefault();
        return dto is null ? NotFound() : Ok(dto);
    }

    private Guid UserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}

/// <summary>FI-D58 send-back projection, filtered to the warehouse / branch locations the caller reads.</summary>
internal static class SendBackReads
{
    private static readonly string[] Codes = ["Shipments.View", "StockTransfers.Receive", "StockTransfers.View"];

    /// <summary>True when the caller's location visibility reaches the send-back (the one rule of the list and detail reads; also the print access check, PD-D43).</summary>
    public static async Task<bool> CanReadAsync(SelloraDbContext db, IEffectivePermissionService permissions, Guid sendBackId, CancellationToken ct) =>
        (await LoadAsync(db, permissions, q => q.Where(b => b.Id == sendBackId), ct)).Count > 0;

    public static async Task<IReadOnlyList<SendBackDto>> LoadAsync(
        SelloraDbContext db, IEffectivePermissionService permissions, Func<IQueryable<ConsignmentSendBack>, IQueryable<ConsignmentSendBack>> filter, CancellationToken ct)
    {
        var visibility = await StockVisibility.LoadAnyAsync(db, permissions, Codes, ct);
        if (visibility is null) return [];

        // Shipments past the Branch filter: the location visibility is the scope (a warehouse reader is not the return trip's branch and vice versa) - applied in SQL
        // before the cap, so a narrow reader never loses its own rows to other branches'.
        var visible = visibility.Ids.ToList();
        var rows = await (from b in filter(db.ConsignmentSendBacks.AsNoTracking().Include(x => x.Lines))
                          join c in db.Consignments.AsNoTracking() on b.ConsignmentId equals c.Id
                          join o in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on c.ShipmentId equals o.Id
                          join r in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on b.ReturnShipmentId equals r.Id
                          where visible.Contains(o.SourceLocationId) || visible.Contains(c.DestinationLocationId)
                          orderby b.CreatedAt descending
                          select new { b, c.ConsignmentNo, Warehouse = o.SourceLocationId, Branch = c.DestinationLocationId, ReturnNo = r.ShipmentNo })
            .Take(500).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var lookups = await ShipmentLookups.LoadAsync(db, ct);
        await lookups.LoadUsersAsync(db, rows.SelectMany(x => new[] { (Guid?)x.b.CreatedByUserId, x.b.ReceivedByUserId, x.b.CancelledByUserId }), ct);
        var lineIds = rows.SelectMany(x => x.b.Lines).Select(l => l.ConsignmentLineId).Distinct().ToList();
        var lines = await db.ConsignmentLines.AsNoTracking().Where(l => lineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var products = await ShipmentReads.ProductsAsync(db, lines.Values.Select(l => l.ProductId), ct);
        var legs = await TripReads.LegsAsync(db, await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(s => rows.Select(x => x.b.ReturnShipmentId).Contains(s.Id)).SelectMany(s => s.Vehicles.Select(v => v.Id)).ToListAsync(ct), ct);
        var legByShipment = await db.ShipmentVehicles.AsNoTracking().Where(v => legs.Keys.Contains(v.Id)).ToDictionaryAsync(v => v.ShipmentId, v => v.Id, ct);

        return rows.Select(x =>
        {
            var b = x.b;
            var vehicle = legByShipment.TryGetValue(b.ReturnShipmentId, out var legId) && legs.TryGetValue(legId, out var leg) ? leg.VehicleNumber : null;
            return new SendBackDto(b.Id, b.ConsignmentId, x.ConsignmentNo, b.Sequence, b.Status, visibility.IsVisible(x.Warehouse) ? "returning" : "sending",
                b.ReturnShipmentId, x.ReturnNo, vehicle, lookups.Location(x.Warehouse), lookups.Location(x.Branch), b.Notes,
                lookups.Actor(b.CreatedByUserId, b.CreatedAt)!, b.DispatchedAt,
                b.ReceivedAt is null ? null : lookups.Actor(b.ReceivedByUserId, b.ReceivedAt),
                b.CancelledAt is null ? null : lookups.Actor(b.CancelledByUserId, b.CancelledAt),
                b.Lines.OrderBy(l => l.Bucket).Select(l =>
                {
                    var line = lines[l.ConsignmentLineId];
                    products.TryGetValue(line.ProductId, out var p);
                    return new SendBackLineDto(l.Id, l.ConsignmentLineId, line.ProductId, p?.Sku, p?.Name, p?.BaseUnitCode, line.UnitCode, line.ConversionFactorToBase,
                        l.Bucket, l.EnteredQty, l.BaseQty, l.ReceivedBaseQty);
                }).ToList());
        }).ToList();
    }
}
