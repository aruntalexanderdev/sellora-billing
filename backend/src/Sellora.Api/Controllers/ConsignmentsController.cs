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
/// FI-D32: consignments as their readers see them. Outgoing = consignments of shipments whose source the caller reads (Shipments.View, source branch
/// scope, ?scope=company for company-level holders). Incoming = consignments bound for a destination location the caller reads (Shipments.View,
/// StockTransfers.View or StockTransfers.Receive): only that consignment, with its own leg, never other destinations, other vehicles or costs. The
/// shipment's source-branch filter is bypassed for the incoming projection on purpose and only fixed shipment header fields are selected.
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/consignments")]
public class ConsignmentsController(SelloraDbContext db, IEffectivePermissionService effectivePermissions, IConsignmentReceivingService receiving) : ControllerBase
{
    private static readonly string[] IncomingCodes = ConsignmentAccess.IncomingCodes;

    [HttpGet]
    [CompanyScopeRead(Permission = "Shipments.View")]
    public async Task<ActionResult<PagedResult<ConsignmentListItemDto>>> List(
        [FromQuery] string? direction, [FromQuery] ConsignmentStatus? status, [FromQuery] Guid? shipmentId,
        [FromQuery] Guid? sourceLocationId, [FromQuery] Guid? destinationLocationId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var dir = direction?.Trim().ToLowerInvariant();
        if (dir is not ("incoming" or "outgoing"))
        {
            ModelState.AddModelError("direction", "Direction must be 'incoming' or 'outgoing'.");
            return ValidationProblem(ModelState);
        }
        var incoming = dir == "incoming";

        var visibility = await StockVisibility.LoadAnyAsync(db, effectivePermissions, incoming ? IncomingCodes : ["Shipments.View"], ct);
        if (visibility is null) return Forbid();
        if (visibility.DenyUnlessVisible(this, incoming ? destinationLocationId : sourceLocationId) is { } denied) return denied;

        var shipmentsQuery = incoming
            ? db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
            : db.Shipments.AsNoTracking();
        var scope = incoming ? visibility.Scope(destinationLocationId)
            : sourceLocationId is { } onlySource ? (visibility.IsShipmentSourceVisible(onlySource) ? [onlySource] : []) : visibility.ShipmentSourceIds();

        var query = from c in db.Consignments.AsNoTracking()
                    join s in shipmentsQuery on c.ShipmentId equals s.Id
                    where c.Status != ConsignmentStatus.Cancelled && s.Status != ShipmentStatus.Cancelled
                    select new { c, s };
        query = incoming
            ? query.Where(x => scope.Contains(x.c.DestinationLocationId))
            : query.Where(x => scope.Contains(x.s.SourceLocationId));

        if (status is not null) query = query.Where(x => x.c.Status == status);
        if (!incoming && shipmentId is not null) query = query.Where(x => x.s.Id == shipmentId);
        if (incoming && sourceLocationId is not null) query = query.Where(x => x.s.SourceLocationId == sourceLocationId);
        if (!incoming && destinationLocationId is not null) query = query.Where(x => x.c.DestinationLocationId == destinationLocationId);

        var lookups = await ShipmentLookups.LoadAsync(db, ct);
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            var lower = term.ToLower();
            var matching = lookups.LocationsMatching(term);
            query = query.Where(x => x.c.ConsignmentNo.ToLower().Contains(lower) || x.s.ShipmentNo.ToLower().Contains(lower)
                || matching.Contains(x.s.SourceLocationId) || matching.Contains(x.c.DestinationLocationId));
        }

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.c.CreatedAt).ThenByDescending(x => x.c.ConsignmentNo)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.c.Id, x.c.ConsignmentNo, x.c.Status, x.c.DestinationLocationId, x.c.DestinationBranchId, x.c.LoadedAt, x.c.DispatchedAt,
                ShipmentId = x.s.Id, x.s.ShipmentNo, ShipmentStatus = x.s.Status, x.s.TransportMode, x.s.PlannedDispatchDate, x.s.SourceLocationId,
                LineCount = x.c.Lines.Count(l => l.Status == ConsignmentLineStatus.Active),
            }).ToListAsync(ct);

        var items = rows.Select(r => new ConsignmentListItemDto(
            r.Id, r.ConsignmentNo, r.Status, dir!, incoming ? null : r.ShipmentId, r.ShipmentNo, r.ShipmentStatus, r.TransportMode, r.PlannedDispatchDate,
            lookups.Location(r.SourceLocationId), lookups.Location(r.DestinationLocationId), lookups.Branch(r.DestinationBranchId),
            r.LineCount, r.LoadedAt, r.DispatchedAt)).ToList();
        return Ok(new PagedResult<ConsignmentListItemDto>(items, total, page, pageSize));
    }

    [HttpGet("{id:guid}")]
    [CompanyScopeRead(Permission = "Shipments.View")]
    public async Task<ActionResult<ConsignmentDetailDto>> Get(Guid id, CancellationToken ct)
    {
        var raw = await (from c in db.Consignments.AsNoTracking()
                         join s in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on c.ShipmentId equals s.Id
                         where c.Id == id && c.Status != ConsignmentStatus.Cancelled && s.Status != ShipmentStatus.Cancelled
                         select new { c, s }).SingleOrDefaultAsync(ct);
        if (raw is null) return NotFound();

        var direction = await DirectionAsync(raw.c, raw.s, ct);
        if (direction is null) return NotFound(); // no existence leak

        var lookups = await ShipmentLookups.LoadAsync(db, ct);
        var receiptCount = await db.ConsignmentReceipts.AsNoTracking().CountAsync(r => r.ConsignmentId == id, ct);
        var dispositionCount = await db.ConsignmentDispositions.AsNoTracking().CountAsync(d => d.ConsignmentId == id, ct);
        var lines = await db.ConsignmentLines.AsNoTracking().Where(l => l.ConsignmentId == id && l.Status == ConsignmentLineStatus.Active)
            .OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var products = await ShipmentReads.ProductsAsync(db, lines.Select(l => l.ProductId), ct);
        var transferIds = lines.Select(l => l.StockTransferId).Distinct().ToList();
        var transferNos = await db.StockTransfers.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(t => transferIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.TransferNo, ct);

        // FI-D57: the live return leg riding back on this consignment's van, if the reader may read it (Branch filter on; otherwise nothing).
        var returnLeg = raw.c.ShipmentVehicleId is { } outLeg
            ? await db.Shipments.AsNoTracking()
                .Where(s => s.ReturnOfShipmentVehicleId == outLeg && s.Status != ShipmentStatus.Cancelled)
                .Select(s => new { s.Id, s.ShipmentNo }).SingleOrDefaultAsync(ct)
            : null;

        // Only this consignment's own leg.
        ConsignmentLegDto? leg = null;
        if (raw.c.ShipmentVehicleId is { } legId)
        {
            var sv = await db.ShipmentVehicles.AsNoTracking().SingleOrDefaultAsync(v => v.Id == legId, ct);
            if (sv is not null)
            {
                var master = sv.VehicleId is { } vid
                    ? await db.Vehicles.AsNoTracking().Where(v => v.Id == vid).Select(v => new { v.VehicleNumber, v.VehicleName }).SingleOrDefaultAsync(ct)
                    : null;
                leg = new ConsignmentLegDto(master?.VehicleNumber ?? sv.ExternalVehicleNumber, master?.VehicleName ?? sv.ExternalDescription, sv.DriverName, sv.DriverPhone, sv.SealNumber);
            }
        }

        var detailLines = lines.Select(l =>
        {
            products.TryGetValue(l.ProductId, out var p);
            return new ConsignmentDetailLineDto(l.Id, transferNos.GetValueOrDefault(l.StockTransferId), l.ProductId, p?.Sku, p?.Name, p?.BaseUnitCode,
                l.ProductUnitId, l.UnitCode, l.EnteredQty, l.AllocatedBaseQty, l.LoadedBaseQty,
                l.ConversionFactorToBase > 0 ? l.LoadedBaseQty / l.ConversionFactorToBase : 0,
                l.DispatchedBaseQty, l.AcceptedBaseQty, l.DamagedBaseQty, l.RejectedBaseQty, l.MissingBaseQty, l.PostedBaseQty, l.ConversionFactorToBase,
                l.DispositionedDamagedBaseQty, l.DispositionedRejectedBaseQty, l.DispositionedMissingBaseQty, ShipmentReads.OpenDiscrepancy(l),
                l.SendBackPendingDamagedBaseQty, l.SendBackPendingRejectedBaseQty);
        }).ToList();

        return Ok(new ConsignmentDetailDto(
            raw.c.Id, raw.c.ConsignmentNo, raw.c.Status, direction, direction == "outgoing" ? raw.s.Id : null, raw.s.ShipmentNo, raw.s.Status,
            raw.s.TransportMode, raw.s.TransportVia, raw.s.ProviderName, raw.s.TransportReference, raw.s.PlannedDispatchDate,
            lookups.Location(raw.s.SourceLocationId), lookups.Location(raw.c.DestinationLocationId), lookups.Branch(raw.c.DestinationBranchId),
            leg, raw.c.LoadedAt, detailLines, raw.c.DispatchedAt, receiptCount,
            dispositionCount, lines.Any(l => ShipmentReads.OpenDiscrepancy(l) > 0),
            raw.c.ExpectedArrivalAt, raw.c.ArrivedAt is null ? null : new StockTransferActorDto(raw.c.ArrivedByUserId, await UserNameAsync(raw.c.ArrivedByUserId, ct), raw.c.ArrivedAt),
            ShipmentReads.IsLate(raw.c, DateTimeOffset.UtcNow),
            raw.c.CratesOut, raw.c.CratesBack, returnLeg?.Id, returnLeg?.ShipmentNo,
            raw.s.ReturnOfShipmentVehicleId is null ? null : (await ShipmentReads.ReturnOfAsync(db, raw.s.ReturnOfShipmentVehicleId, ct))?.ShipmentNo));
    }

    /// <summary>FI-D58: earmarks posted, open damaged / rejected goods onto the van's return trip (opened if needed). StockTransfers.Receive at the destination.</summary>
    [HttpPost("{id:guid}/send-backs")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public async Task<ActionResult<SendBackDto>> CreateSendBack(Guid id, CreateSendBackRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var input = new CreateSendBackInput(request.Lines.Select(l => new SendBackLineInput(l.ConsignmentLineId!.Value, l.Bucket!.Value, l.Quantity)).ToList(), request.Notes, key) { AiAssistedFields = request.AiAssistedFields.ToDomain() };
        try
        {
            var sendBack = await receiving.CreateSendBackAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct);
            if (sendBack is null) return NotFound();
            var dto = (await SendBackReads.LoadAsync(db, effectivePermissions, q => q.Where(b => b.Id == sendBack.Id), ct)).SingleOrDefault();
            return dto is null ? NotFound() : Ok(dto);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>FI-D58: the send-backs of a consignment the caller reads.</summary>
    [HttpGet("{id:guid}/send-backs")]
    public async Task<ActionResult<IReadOnlyList<SendBackDto>>> ListSendBacks(Guid id, CancellationToken ct)
    {
        if (!await CanReadAsync(id, ct)) return NotFound();
        return Ok(await SendBackReads.LoadAsync(db, effectivePermissions, q => q.Where(b => b.ConsignmentId == id), ct));
    }

    /// <summary>FI-D57: crates / empties handed back to the driver at the destination (StockTransfers.Receive there), once dispatched.</summary>
    [HttpPut("{id:guid}/crates-back")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public async Task<ActionResult<ConsignmentDetailDto>> SetCratesBack(Guid id, SetCratesBackRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        try
        {
            if (await receiving.SetCratesBackAsync(id, request.CratesBack, UserId(), HttpContext.TraceIdentifier, ct) is null) return NotFound();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        return await Get(id, ct);
    }

    /// <summary>FI-D53: marks an in-transit consignment arrived at its destination (gate-in, before counting). StockTransfers.Receive at the destination; idempotent by state.</summary>
    [HttpPost("{id:guid}/arrive")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public async Task<ActionResult<ConsignmentDetailDto>> Arrive(Guid id, CancellationToken ct)
    {
        try
        {
            var consignment = await receiving.ArriveAsync(id, UserId(), HttpContext.TraceIdentifier, ct);
            if (consignment is null) return NotFound();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        return await Get(id, ct);
    }

    // ---- receipts (FI-D35) ----

    /// <summary>Records a Verified receipt (accepted / damaged / rejected / missing per line, in the line's unit). Moves no stock. Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/receipts")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public async Task<ActionResult<ConsignmentReceiptDto>> RecordReceipt(Guid id, RecordReceiptRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var input = new RecordReceiptInput(
            request.Lines.Select(l => new ReceiptLineInput(l.ConsignmentLineId!.Value, l.AcceptedQuantity, l.DamagedQuantity, l.RejectedQuantity, l.MissingQuantity)).ToList(),
            request.Notes, key) { AiAssistedFields = request.AiAssistedFields.ToDomain() };
        try
        {
            var receipt = await receiving.RecordAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct);
            if (receipt is null) return NotFound();
            var dto = (await ShipmentReads.LoadReceiptsAsync(db, id, receipt.Id, ct)).SingleOrDefault();
            return dto is null ? NotFound() : CreatedAtAction(nameof(GetReceipt), new { id, receiptId = dto.Id }, dto);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>Posts a Verified receipt (Direct policy only; a SupervisorApproval receipt is refused with 400, use approve): its accepted quantity moves Transit to the destination, exactly once (a repeat is a no-op). Separation of duties applies when the receipt snapshotted it. Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/receipts/{receiptId:guid}/post")]
    [Authorize(Policy = "StockTransfers.Receive")]
    public async Task<ActionResult<ConsignmentReceiptDto>> PostReceipt(Guid id, Guid receiptId, CancellationToken ct)
    {
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var receipt = await receiving.PostAsync(id, receiptId, new PostReceiptInput(key), UserId(), HttpContext.TraceIdentifier, ct);
            if (receipt is null) return NotFound();
            var dto = (await ShipmentReads.LoadReceiptsAsync(db, id, receipt.Id, ct)).SingleOrDefault();
            return dto is null ? NotFound() : Ok(dto);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>Approves a PendingApproval receipt (SupervisorApproval policy): posts it exactly like post does. StockTransfers.ApproveReceipt at the destination, otherwise 404. Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/receipts/{receiptId:guid}/approve")]
    [Authorize(Policy = "StockTransfers.ApproveReceipt")]
    public async Task<ActionResult<ConsignmentReceiptDto>> ApproveReceipt(Guid id, Guid receiptId, CancellationToken ct)
    {
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var receipt = await receiving.ApproveAsync(id, receiptId, new ApproveReceiptInput(key), UserId(), HttpContext.TraceIdentifier, ct);
            if (receipt is null) return NotFound();
            var dto = (await ShipmentReads.LoadReceiptsAsync(db, id, receipt.Id, ct)).SingleOrDefault();
            return dto is null ? NotFound() : Ok(dto);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>Rejects an unposted receipt for correction (reason required): its quantities stop counting as accounted. Direct policy needs Receive, SupervisorApproval needs ApproveReceipt at the destination (otherwise 404). Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/receipts/{receiptId:guid}/reject")]
    [Authorize(Policy = "StockTransfers.Receive|StockTransfers.ApproveReceipt")] // any-of; the service then checks the code the receipt's snapshotted policy needs, at the destination (404 otherwise)
    public async Task<ActionResult<ConsignmentReceiptDto>> RejectReceipt(Guid id, Guid receiptId, RejectReceiptRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        try
        {
            var receipt = await receiving.RejectAsync(id, receiptId, new RejectReceiptInput(request.Reason, key) { AiAssistedFields = request.AiAssistedFields.ToDomain() }, UserId(), HttpContext.TraceIdentifier, ct);
            if (receipt is null) return NotFound();
            var dto = (await ShipmentReads.LoadReceiptsAsync(db, id, receipt.Id, ct)).SingleOrDefault();
            return dto is null ? NotFound() : Ok(dto);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    // ---- dispositions (FI-D40) ----

    /// <summary>Resolves damaged / rejected / missing quantity of POSTED receipts: write off, return to the shipment source, or accept to the destination. Company-level StockTransfers.Resolve. Header key: Idempotency-Key.</summary>
    [HttpPost("{id:guid}/dispositions")]
    [Authorize(Policy = "StockTransfers.Resolve")]
    public async Task<ActionResult<ConsignmentDispositionDto>> RecordDisposition(Guid id, RecordDispositionRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var input = new RecordDispositionInput(
            request.Reason,
            request.Lines.Select(l => new DispositionLineInput(l.ConsignmentLineId!.Value, l.Bucket!.Value, l.Action!.Value, l.Quantity)).ToList(),
            key) { AiAssistedFields = request.AiAssistedFields.ToDomain() };
        try
        {
            var disposition = await receiving.DispositionAsync(id, input, UserId(), HttpContext.TraceIdentifier, ct);
            if (disposition is null) return NotFound();
            var dto = (await ShipmentReads.LoadDispositionsAsync(db, id, disposition.Id, ct)).SingleOrDefault();
            return dto is null ? NotFound() : CreatedAtAction(nameof(ListDispositions), new { id }, dto);
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>Dispositions of a consignment, oldest first. Readable by whoever may read the consignment.</summary>
    [HttpGet("{id:guid}/dispositions")]
    public async Task<ActionResult<IReadOnlyList<ConsignmentDispositionDto>>> ListDispositions(Guid id, CancellationToken ct)
    {
        if (!await CanReadAsync(id, ct)) return NotFound();
        return Ok(await ShipmentReads.LoadDispositionsAsync(db, id, null, ct));
    }

    /// <summary>Receipts of a consignment, oldest first. Readable by whoever may read the consignment (source or destination side).</summary>
    [HttpGet("{id:guid}/receipts")]
    public async Task<ActionResult<IReadOnlyList<ConsignmentReceiptDto>>> ListReceipts(Guid id, CancellationToken ct)
    {
        if (!await CanReadAsync(id, ct)) return NotFound();
        return Ok(await ShipmentReads.LoadReceiptsAsync(db, id, null, ct));
    }

    [HttpGet("{id:guid}/receipts/{receiptId:guid}")]
    public async Task<ActionResult<ConsignmentReceiptDto>> GetReceipt(Guid id, Guid receiptId, CancellationToken ct)
    {
        if (!await CanReadAsync(id, ct)) return NotFound();
        var dto = (await ShipmentReads.LoadReceiptsAsync(db, id, receiptId, ct)).SingleOrDefault();
        return dto is null ? NotFound() : Ok(dto);
    }

    private Guid UserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);

    private async Task<string?> UserNameAsync(Guid? userId, CancellationToken ct) => userId is not { } uid ? null
        : await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => (u.FirstName + " " + u.LastName).Trim()).SingleOrDefaultAsync(ct);

    private Task<bool> CanReadAsync(Guid consignmentId, CancellationToken ct) => ConsignmentAccess.CanReadAsync(db, effectivePermissions, consignmentId, ct);

    private Task<string?> DirectionAsync(Consignment c, Shipment s, CancellationToken ct) => ConsignmentAccess.DirectionAsync(db, effectivePermissions, c, s, ct);
}

/// <summary>
/// FI-D32 consignment visibility, shared by the consignment reads and the print access check (PD-D43): a consignment is readable outgoing (Shipments.View, the shipment inside
/// the Branch filter and its source visible) or incoming (its destination visible); a cancelled consignment or one of a cancelled shipment is not readable.
/// </summary>
internal static class ConsignmentAccess
{
    public static readonly string[] IncomingCodes = ["Shipments.View", "StockTransfers.Receive", "StockTransfers.View"];

    public static async Task<bool> CanReadAsync(SelloraDbContext db, IEffectivePermissionService effectivePermissions, Guid consignmentId, CancellationToken ct)
    {
        var raw = await (from c in db.Consignments.AsNoTracking()
                         join s in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on c.ShipmentId equals s.Id
                         where c.Id == consignmentId && c.Status != ConsignmentStatus.Cancelled && s.Status != ShipmentStatus.Cancelled
                         select new { c, s }).SingleOrDefaultAsync(ct);
        return raw is not null && await DirectionAsync(db, effectivePermissions, raw.c, raw.s, ct) is not null;
    }

    // Outgoing first (the richer view): needs Shipments.View, the shipment inside the Branch filter and its source visible; else incoming (destination visible).
    public static async Task<string?> DirectionAsync(SelloraDbContext db, IEffectivePermissionService effectivePermissions, Consignment c, Shipment s, CancellationToken ct)
    {
        if (await PickCodeAsync(effectivePermissions, ["Shipments.View"], ct) is { } outCode)
        {
            var visible = await db.Shipments.AsNoTracking().AnyAsync(x => x.Id == s.Id, ct)
                && (await StockVisibility.LoadAsync(db, effectivePermissions, outCode, ct)).IsShipmentSourceVisible(s.SourceLocationId);
            if (visible) return "outgoing";
        }
        if (await StockVisibility.LoadAnyAsync(db, effectivePermissions, IncomingCodes, ct) is { } inVisibility && inVisibility.IsVisible(c.DestinationLocationId))
        {
            return "incoming";
        }
        return null;
    }

    // The first of the codes the caller holds at some branch (company-level or branch role), else null.
    private static async Task<string?> PickCodeAsync(IEffectivePermissionService effectivePermissions, IEnumerable<string> codes, CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        foreach (var code in codes)
        {
            var permitted = set.PermittedBranches(code);
            if (permitted is null || permitted.Count > 0) return code;
        }
        return null;
    }
}
