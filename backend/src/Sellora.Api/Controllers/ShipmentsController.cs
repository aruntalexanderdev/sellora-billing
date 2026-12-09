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
/// Phase 04 shipments (FI-D29..D33). No class-level policy: each action names its permission (Shipments.View / Plan / Load). Reads are scoped by the
/// "Branch" query filter on Shipments (source branch; company-level sources are visible to every member) and by <see cref="StockVisibility"/> on the
/// source location; a hidden shipment is a 404. Every write answers with the shared detail projection so a fresh post and an idempotent replay
/// return the same shape. Business rules live in <see cref="IShipmentService"/>.
/// </summary>
[ApiController]
[Route("api/v1/shipments")]
public class ShipmentsController(IShipmentService shipments, SelloraDbContext db, IEffectivePermissionService effectivePermissions) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "Shipments.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<PagedResult<ShipmentListItemDto>>> List(
        [FromQuery] ShipmentStatus? status, [FromQuery] TransportMode? mode, [FromQuery] Guid? sourceLocationId, [FromQuery] string? search,
        [FromQuery] Guid? stockTransferId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Shipments.View", ct);
        if (visibility.DenyUnlessVisible(this, sourceLocationId) is { } denied) return denied;
        if (sourceLocationId is { } asked && !visibility.IsShipmentSourceVisible(asked)) return Ok(new PagedResult<ShipmentListItemDto>([], 0, page, pageSize));
        var sources = sourceLocationId is { } one ? [one] : visibility.ShipmentSourceIds();

        var query = db.Shipments.AsNoTracking().Where(s => sources.Contains(s.SourceLocationId));
        if (status is not null) query = query.Where(s => s.Status == status);
        if (mode is not null) query = query.Where(s => s.TransportMode == mode);
        // FI-D43d: shipments that currently carry one transfer request: an Active line of it in a non-cancelled consignment.
        if (stockTransferId is { } transferId)
            query = query.Where(s => db.Consignments.Any(c => c.ShipmentId == s.Id && c.Status != ConsignmentStatus.Cancelled
                && c.Lines.Any(l => l.StockTransferId == transferId && l.Status == ConsignmentLineStatus.Active)));

        var lookups = await ShipmentLookups.LoadAsync(db, ct);
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var lower = term.ToLower();
            var matching = lookups.LocationsMatching(term);
            query = query.Where(s => s.ShipmentNo.ToLower().Contains(lower)
                || (s.ProviderName != null && s.ProviderName.ToLower().Contains(lower))
                || (s.TransportReference != null && s.TransportReference.ToLower().Contains(lower))
                || matching.Contains(s.SourceLocationId)
                || db.Consignments.Any(c => c.ShipmentId == s.Id && c.Status != ConsignmentStatus.Cancelled
                    && (c.ConsignmentNo.ToLower().Contains(lower) || matching.Contains(c.DestinationLocationId))));
        }

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.ShipmentNo)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new
            {
                s.Id, s.ShipmentNo, s.Status, s.TransportMode, s.TransportVia, s.ProviderName, s.TransportReference, s.PlannedDispatchDate,
                s.BranchId, s.SourceLocationId, s.CreatedAt,
                ConsignmentCount = s.Consignments.Count(c => c.Status != ConsignmentStatus.Cancelled),
                LineCount = s.Consignments.Where(c => c.Status != ConsignmentStatus.Cancelled).SelectMany(c => c.Lines).Count(l => l.Status == ConsignmentLineStatus.Active),
                VehicleCount = s.Vehicles.Count,
            }).ToListAsync(ct);

        var items = rows.Select(r => new ShipmentListItemDto(
            r.Id, r.ShipmentNo, r.Status, r.TransportMode, r.TransportVia, r.ProviderName, r.TransportReference, r.PlannedDispatchDate,
            lookups.Branch(r.BranchId), lookups.Location(r.SourceLocationId), r.ConsignmentCount, r.LineCount, r.VehicleCount, r.CreatedAt)).ToList();
        return Ok(new PagedResult<ShipmentListItemDto>(items, total, page, pageSize));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "Shipments.View")]
    [CompanyScopeRead]
    public async Task<ActionResult<ShipmentDto>> Get(Guid id, CancellationToken ct)
    {
        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Shipments.View", ct);
        var dto = await ShipmentReads.LoadShipmentAsync(db, id, ct, visibility);
        return dto is null ? NotFound() : Ok(dto);
    }

    /// <summary>
    /// Own-fleet picker for a shipment's vehicles. Branch planners hold Shipments.Plan but not the company-only Company.Vehicles.View, so the
    /// vehicle master is not readable for them; this returns exactly what <see cref="IShipmentService.AddVehicleAsync"/> accepts: active
    /// vehicles that are central (unassigned) or assigned to the shipment's branch, minus those already on it. Hidden shipment = 404.
    /// </summary>
    [HttpGet("{id:guid}/eligible-vehicles")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<IReadOnlyList<ShipmentEligibleVehicleDto>>> EligibleVehicles(Guid id, CancellationToken ct)
    {
        var shipment = await db.Shipments.AsNoTracking().Where(s => s.Id == id)
            .Select(s => new { s.BranchId, s.SourceLocationId, s.TransportVia, Taken = s.Vehicles.Where(v => v.VehicleId != null).Select(v => v.VehicleId!.Value).ToList() })
            .SingleOrDefaultAsync(ct);
        if (shipment is null) return NotFound();
        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Shipments.Plan", ct);
        if (!visibility.IsShipmentSourceVisible(shipment.SourceLocationId)) return NotFound();
        if (shipment.TransportVia != TransportVia.OwnFleet) return Ok(Array.Empty<ShipmentEligibleVehicleDto>());

        var companyId = db.CompanyContext.RequireCompanyId();
        var branchId = shipment.BranchId;
        var vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId && v.IsActive && (v.AssignedBranchId == null || v.AssignedBranchId == branchId) && !shipment.Taken.Contains(v.Id))
            .OrderBy(v => v.VehicleNumber)
            .Select(v => new ShipmentEligibleVehicleDto(v.Id, v.VehicleNumber, v.VehicleName, v.VehicleType.ToString(), v.AssignedBranchId, v.IsActive))
            .ToListAsync(ct);
        return Ok(vehicles);
    }

    [HttpPost]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> Create(CreateShipmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);

        var input = new CreateShipmentInput(request.SourceLocationId!.Value, request.TransportMode!.Value, request.TransportVia!.Value,
            request.ProviderName, request.ProviderContact, request.TransportReference, request.PlannedDispatchDate, request.Notes, key) { AiAssistedFields = request.AiAssistedFields.ToDomain() };

        return await RunAsync<ShipmentDto>(async () =>
        {
            var shipment = await shipments.CreateAsync(input, UserId(), HttpContext.TraceIdentifier, ct);
            var dto = await ShipmentReads.LoadShipmentAsync(db, shipment.Id, ct);
            return dto is null ? NotFound() : CreatedAtAction(nameof(Get), new { id = dto.Id }, dto);
        });
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> Update(Guid id, UpdateShipmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var input = new UpdateShipmentInput(request.TransportMode!.Value, request.TransportVia!.Value,
            request.ProviderName, request.ProviderContact, request.TransportReference, request.PlannedDispatchDate, request.Notes) { AiAssistedFields = request.AiAssistedFields.ToDomain() };
        return await RunAsync(async () => await RespondAsync(await shipments.UpdateAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> Cancel(Guid id, ShipmentReasonRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        return await RunAsync<ShipmentDto>(async () =>
            await RespondAsync(await shipments.CancelAsync(id, request.Reason.Trim(), UserId(), key, HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpPost("{id:guid}/vehicles")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> AddVehicle(Guid id, AddShipmentVehicleRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var input = new ShipmentVehicleInput(request.VehicleId, request.ExternalVehicleNumber, request.ExternalDescription, request.DriverName, request.DriverPhone, request.SealNumber);
        return await RunAsync(async () => await RespondAsync(await shipments.AddVehicleAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    /// <summary>FI-D54: driver / seal details of a leg until dispatch. Planners and loaders (any-of; the service checks the source fit).</summary>
    [HttpPut("{id:guid}/vehicles/{shipmentVehicleId:guid}")]
    [Authorize(Policy = "Shipments.Plan|Shipments.Load")]
    public async Task<ActionResult<ShipmentDto>> UpdateVehicle(Guid id, Guid shipmentVehicleId, UpdateShipmentVehicleRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        var input = new UpdateShipmentVehicleInput(request.DriverName, request.DriverPhone, request.SealNumber);
        return await RunAsync(async () => await RespondAsync(await shipments.UpdateVehicleAsync(id, shipmentVehicleId, input, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    /// <summary>FI-D54: sets or clears a consignment's expected arrival, until it has arrived (also while in transit, to report a delay).</summary>
    [HttpPut("{id:guid}/consignments/{consignmentId:guid}/expected-arrival")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> SetExpectedArrival(Guid id, Guid consignmentId, SetExpectedArrivalRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        return await RunAsync(async () => await RespondAsync(
            await shipments.SetExpectedArrivalAsync(id, consignmentId, request.ExpectedArrivalAt, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    /// <summary>FI-D57: return leg on the van of an arrived consignment (Shipments.Plan at its destination). Hidden / not plannable = 404.</summary>
    [HttpPost("return-legs")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> CreateReturnLeg(CreateReturnLegRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        return await RunAsync(async () => await RespondAsync(
            await shipments.CreateReturnLegAsync(request.ConsignmentId!.Value, key, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    /// <summary>FI-D57: crates / empties sent with a consignment, until dispatch (planners and loaders).</summary>
    [HttpPut("{id:guid}/consignments/{consignmentId:guid}/crates")]
    [Authorize(Policy = "Shipments.Plan|Shipments.Load")]
    public async Task<ActionResult<ShipmentDto>> SetCratesOut(Guid id, Guid consignmentId, SetCratesOutRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        return await RunAsync(async () => await RespondAsync(
            await shipments.SetCratesOutAsync(id, consignmentId, request.CratesOut, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpDelete("{id:guid}/vehicles/{shipmentVehicleId:guid}")]
    [Authorize(Policy = "Shipments.Plan")]
    public Task<ActionResult<ShipmentDto>> RemoveVehicle(Guid id, Guid shipmentVehicleId, CancellationToken ct) =>
        RunAsync(async () => await RespondAsync(await shipments.RemoveVehicleAsync(id, shipmentVehicleId, UserId(), HttpContext.TraceIdentifier, ct), ct));

    [HttpPost("{id:guid}/allocations")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> Allocate(Guid id, AllocateShipmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var input = new AllocateShipmentInput(request.StockTransferLineId!.Value, request.ProductUnitId!.Value, request.Quantity, key, request.ShipmentVehicleId);
        return await RunAsync(async () => await RespondAsync(await shipments.AllocateAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpPut("{id:guid}/allocations/{consignmentLineId:guid}")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> ChangeAllocation(Guid id, Guid consignmentLineId, ChangeAllocationRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        return await RunAsync(async () => await RespondAsync(
            await shipments.ChangeAllocationAsync(id, consignmentLineId, new ChangeAllocationInput(request.Quantity, key), UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    /// <summary>FI-D56: moves unloaded allocated quantity to the same destination's consignment on another vehicle (Draft / Loading). Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/allocations/{consignmentLineId:guid}/move")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> MoveAllocation(Guid id, Guid consignmentLineId, MoveAllocationRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        return await RunAsync(async () => await RespondAsync(await shipments.MoveAllocationAsync(id, consignmentLineId,
            new MoveAllocationInput(request.ShipmentVehicleId, request.Quantity, key), UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpDelete("{id:guid}/allocations/{consignmentLineId:guid}")]
    [Authorize(Policy = "Shipments.Plan")]
    public Task<ActionResult<ShipmentDto>> CancelAllocation(Guid id, Guid consignmentLineId, CancellationToken ct) =>
        RunAsync(async () => await RespondAsync(await shipments.CancelAllocationAsync(id, consignmentLineId, UserId(), HttpContext.TraceIdentifier, ct), ct));

    [HttpPut("{id:guid}/consignments/{consignmentId:guid}/vehicle")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> AssignVehicle(Guid id, Guid consignmentId, AssignConsignmentVehicleRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        return await RunAsync(async () => await RespondAsync(
            await shipments.AssignVehicleAsync(id, consignmentId, request.ShipmentVehicleId, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpPost("{id:guid}/consignments/{consignmentId:guid}/cancel")]
    [Authorize(Policy = "Shipments.Plan")]
    public async Task<ActionResult<ShipmentDto>> CancelConsignment(Guid id, Guid consignmentId, ShipmentReasonRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        return await RunAsync(async () => await RespondAsync(
            await shipments.CancelConsignmentAsync(id, consignmentId, request.Reason.Trim(), UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    [HttpPost("{id:guid}/consignments/{consignmentId:guid}/load")]
    [Authorize(Policy = "Shipments.Load")]
    public async Task<ActionResult<ShipmentDto>> Load(Guid id, Guid consignmentId, LoadConsignmentRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var input = new LoadConsignmentInput(request.Lines.Select(l => new LoadConsignmentLineInput(l.ConsignmentLineId!.Value, l.LoadedQuantity)).ToList(), key);
        return await RunAsync(async () => await RespondAsync(await shipments.LoadAsync(id, consignmentId, input, UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    /// <summary>FI-D34: dispatches a ReadyToDispatch shipment (consumes the reservations, moves the loaded stock to Transit). Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/dispatch")]
    [Authorize(Policy = "StockTransfers.Dispatch")]
    public async Task<ActionResult<ShipmentDto>> Dispatch(Guid id, CancellationToken ct)
    {
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        return await RunAsync(async () => await RespondAsync(await shipments.DispatchAsync(id, new DispatchShipmentInput(key), UserId(), HttpContext.TraceIdentifier, ct), ct));
    }

    // ---- helpers ----

    private Guid UserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);

    private async Task<ActionResult<ShipmentDto>> RespondAsync(Shipment? shipment, CancellationToken ct)
    {
        if (shipment is null) return NotFound();
        var dto = await ShipmentReads.LoadShipmentAsync(db, shipment.Id, ct);
        return dto is null ? NotFound() : Ok(dto);
    }

    /// <summary>DomainValidationException → 400 ValidationProblemDetails keyed by the request field.</summary>
    private async Task<ActionResult<T>> RunAsync<T>(Func<Task<ActionResult<T>>> action)
    {
        try
        {
            return await action();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }
}
