using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Notifications;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Phase 04 (FI-D29..D33) shipment planning, allocation, reservations and loading. Entered quantities are converted to base units once
/// (the allocation's unit snapshot) and everything stateful is base units. Nothing here posts stock: allocation moves
/// <c>StockItem.ReservedQuantity</c> and the Active <see cref="StockReservation"/> in step, and the request line's AllocatedBaseQty with them.
/// Lock order for every operation: idempotency advisory lock → shipment header FOR UPDATE → transfer headers FOR UPDATE (id order) →
/// products KEY SHARE → locations KEY SHARE → StockItems ensure + FOR UPDATE (location, product order). Loading, vehicles and header edits
/// stop after the shipment header (no stock is touched).
/// Status decisions: a shipment stays Draft while it is only being planned (allocations, vehicles); the first recorded loading makes it Loading;
/// it becomes ReadyToDispatch when every live consignment is Loaded and the mode reference is valid, and falls back to Loading / Draft when
/// loading is corrected downwards or the plan changes. ReadyToDispatch accepts loading corrections, consignment/shipment cancellation and
/// reservation release only; planning edits need Draft / Loading.
/// </summary>
public class ShipmentService(SelloraDbContext db, IEffectivePermissionService? permissions = null, INotificationPublisher? notifications = null) : IShipmentService
{
    private const int MaxText = 120;
    private const string SourceField = "sourceLocationId";
    private const string InvalidLocation = "Select a valid, active stock location.";

    // ------------------------------------------------------------------ create / header

    public async Task<Shipment> CreateAsync(CreateShipmentInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var header = NormalizeHeader(input.TransportMode, input.TransportVia, input.ProviderName, input.ProviderContact, input.TransportReference, input.Notes);

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.Shipment, input.IdempotencyKey, ct) is { } existingId)
        {
            return await LoadGraphAsync(existingId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        var (source, effectiveBranch) = await ResolveSourceAsync(input.SourceLocationId, ct);
        await EnsureFitAsync("Shipments.Plan", source, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [source.Id], ct);
        await ResolveSourceAsync(input.SourceLocationId, ct);

        var now = DateTimeOffset.UtcNow;
        var shipment = new Shipment
        {
            Id = Guid.NewGuid(),
            ShipmentNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Shipment, branch, ct),
            BranchId = effectiveBranch,
            SourceLocationId = source.Id,
            Status = ShipmentStatus.Draft,
            TransportMode = input.TransportMode,
            TransportVia = input.TransportVia,
            ProviderName = header.Provider,
            ProviderContact = header.Contact,
            TransportReference = header.Reference,
            PlannedDispatchDate = input.PlannedDispatchDate,
            Notes = header.Notes,
            CreatedAt = now,
            CreatedByUserId = userId,
        };
        db.Shipments.Add(shipment);
        Audit(userId, correlationId, AuditActions.ShipmentCreated, AuditTargets.Shipment, shipment.Id, null, null, Snapshot(shipment));
        await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.ShipmentPlanned, NotificationCategories.Stock, ["Shipments.View"],
            [shipment.BranchId], shipment.BranchId, new NotificationDocument(NotificationDocumentTypes.Shipment, shipment.Id, shipment.ShipmentNo),
            new { shipmentNo = shipment.ShipmentNo, sourceBranchId = shipment.BranchId }), ct);

        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.Shipment, shipment.Id, _ => shipment.Notes);
        Idempotency.Record(db, userId, Idempotency.Shipment, input.IdempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return shipment;
    }

    public async Task<Shipment?> UpdateAsync(Guid id, UpdateShipmentInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var header = NormalizeHeader(input.TransportMode, input.TransportVia, input.ProviderName, input.ProviderContact, input.TransportReference, input.Notes);

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsurePlannable(shipment);
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        // Switching own fleet / external provider is only possible while no vehicle of the other kind is attached.
        if (input.TransportVia != shipment.TransportVia && shipment.Vehicles.Count > 0)
        {
            throw new DomainValidationException("transportVia", "Remove the vehicles before changing between own fleet and an external provider.");
        }

        var before = Snapshot(shipment);
        shipment.TransportMode = input.TransportMode;
        shipment.TransportVia = input.TransportVia;
        shipment.ProviderName = header.Provider;
        shipment.ProviderContact = header.Contact;
        shipment.TransportReference = header.Reference;
        shipment.PlannedDispatchDate = input.PlannedDispatchDate;
        shipment.Notes = header.Notes;

        var now = DateTimeOffset.UtcNow;
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentUpdated, AuditTargets.Shipment, shipment.Id, null, before, Snapshot(shipment));
        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.Shipment, shipment.Id, _ => shipment.Notes);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    // ------------------------------------------------------------------ vehicles

    public async Task<Shipment?> AddVehicleAsync(Guid id, ShipmentVehicleInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var driverName = Text(input.DriverName, "driverName", false);
        var driverPhone = Text(input.DriverPhone, "driverPhone", false, 30);
        var externalNumber = Text(input.ExternalVehicleNumber, "externalVehicleNumber", false, 40);
        var externalDescription = Text(input.ExternalDescription, "externalDescription", false);
        var sealNumber = Text(input.SealNumber, "sealNumber", false, 40);

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsurePlannable(shipment);
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        if (shipment.TransportVia == TransportVia.OwnFleet)
        {
            if (input.VehicleId is not { } vehicleId) throw new DomainValidationException("vehicleId", "Select a vehicle of the own fleet.");
            if (externalNumber is not null) throw new DomainValidationException("externalVehicleNumber", "An own-fleet shipment uses vehicles from the vehicle master.");

            var companyId = db.CompanyContext.RequireCompanyId();
            var vehicle = await db.Vehicles.AsNoTracking().SingleOrDefaultAsync(v => v.CompanyId == companyId && v.Id == vehicleId, ct);
            // Scope: active, and central (unassigned) or assigned to the shipment's source branch. Unknown, foreign and out-of-scope share one message.
            if (vehicle is null || !vehicle.IsActive || (vehicle.AssignedBranchId is { } assigned && assigned != shipment.BranchId))
            {
                throw new DomainValidationException("vehicleId", "Select a valid, active vehicle available to the source branch.");
            }
            if (shipment.Vehicles.Any(v => v.VehicleId == vehicleId))
            {
                throw new DomainValidationException("vehicleId", "This vehicle is already on the shipment.");
            }
        }
        else
        {
            if (input.VehicleId is not null) throw new DomainValidationException("vehicleId", "An external-provider shipment uses external vehicle details.");
            if (externalNumber is null) throw new DomainValidationException("externalVehicleNumber", "Enter the external vehicle number.");
        }

        var now = DateTimeOffset.UtcNow;
        var row = new ShipmentVehicle
        {
            // Children of a tracked principal are added explicitly with their company set: a Guid key set by us would make navigation fix-up
            // treat the row as existing, and CompanyId (part of the composite FK) must already match the principal.
            CompanyId = shipment.CompanyId,
            Id = Guid.NewGuid(),
            ShipmentId = shipment.Id,
            Sequence = shipment.Vehicles.Count == 0 ? 1 : shipment.Vehicles.Max(v => v.Sequence) + 1,
            VehicleId = shipment.TransportVia == TransportVia.OwnFleet ? input.VehicleId : null,
            ExternalVehicleNumber = shipment.TransportVia == TransportVia.OwnFleet ? null : externalNumber,
            ExternalDescription = shipment.TransportVia == TransportVia.OwnFleet ? null : externalDescription,
            DriverName = driverName,
            DriverPhone = driverPhone,
            SealNumber = sealNumber,
            CreatedAt = now,
        };
        db.ShipmentVehicles.Add(row);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentVehicleAdded, AuditTargets.Shipment, shipment.Id, null, null,
            new { shipmentNo = shipment.ShipmentNo, shipmentVehicleId = row.Id, row.Sequence, row.VehicleId, row.ExternalVehicleNumber });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> UpdateVehicleAsync(Guid id, Guid shipmentVehicleId, UpdateShipmentVehicleInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var driverName = Text(input.DriverName, "driverName", false);
        var driverPhone = Text(input.DriverPhone, "driverPhone", false, 30);
        var sealNumber = Text(input.SealNumber, "sealNumber", false, 40);

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch);
        // Planners and loaders both maintain the leg (the loader applies the seal): the company-level code that is held wins, else the working branch must fit.
        var code = await StockLocationRules.HasCompanyLevelAsync(permissions, "Shipments.Plan", ct) ? "Shipments.Plan"
            : await StockLocationRules.HasCompanyLevelAsync(permissions, "Shipments.Load", ct) ? "Shipments.Load" : "Shipments.Plan";
        await EnsureFitAsync(code, await LoadSourceAsync(shipment, ct), ct);

        var row = shipment.Vehicles.SingleOrDefault(v => v.Id == shipmentVehicleId)
            ?? throw new DomainValidationException("shipmentVehicleId", "This vehicle is not on the shipment.");
        var before = new { row.DriverName, row.DriverPhone, row.SealNumber };
        if (before.DriverName == driverName && before.DriverPhone == driverPhone && before.SealNumber == sealNumber) return shipment;

        var now = DateTimeOffset.UtcNow;
        row.DriverName = driverName;
        row.DriverPhone = driverPhone;
        row.SealNumber = sealNumber;
        Touch(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentVehicleUpdated, AuditTargets.Shipment, shipment.Id, null, before,
            new { shipmentNo = shipment.ShipmentNo, shipmentVehicleId = row.Id, row.DriverName, row.DriverPhone, row.SealNumber });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> RemoveVehicleAsync(Guid id, Guid shipmentVehicleId, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading);
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        var row = shipment.Vehicles.SingleOrDefault(v => v.Id == shipmentVehicleId)
            ?? throw new DomainValidationException("shipmentVehicleId", "This vehicle is not on the shipment.");
        if (shipment.Consignments.Any(c => c.Status != ConsignmentStatus.Cancelled && c.ShipmentVehicleId == row.Id))
        {
            throw new DomainValidationException("shipmentVehicleId", "A consignment is assigned to this vehicle; assign it to another vehicle first.");
        }

        var now = DateTimeOffset.UtcNow;
        shipment.Vehicles.Remove(row);
        db.ShipmentVehicles.Remove(row);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentVehicleRemoved, AuditTargets.Shipment, shipment.Id, null,
            new { shipmentVehicleId = row.Id, row.Sequence }, new { shipmentNo = shipment.ShipmentNo });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    // ------------------------------------------------------------------ cancel

    public async Task<Shipment?> CancelAsync(Guid id, string reason, Guid userId, string? idempotencyKey = null, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true, 300)!;

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentCancel, idempotencyKey, ct) is { } existingId)
        {
            if (existingId != id) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different shipment.");
            return await LoadGraphAsync(id, ct) ?? throw ReplayHidden();
        }

        // FI-D58 lock order (outbound shipment before return leg, as send-back create / cancel / receive): a return leg's Planned send-backs earmark lines of the
        // outbound shipments, so those are locked first (id order).
        var outboundIds = await (from b in db.ConsignmentSendBacks.AsNoTracking()
                                 join c in db.Consignments.AsNoTracking() on b.ConsignmentId equals c.Id
                                 where b.ReturnShipmentId == id && b.Status == SendBackStatus.Planned
                                 select c.ShipmentId).Distinct().ToListAsync(ct);
        foreach (var outboundId in outboundIds.Order()) await StockLocks.LockShipmentAsync(db, outboundId, ct);

        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        var source = await LoadSourceAsync(shipment, ct);
        await EnsureFitAsync("Shipments.Plan", source, ct);
        if (shipment.Status == ShipmentStatus.Cancelled) return Finish(shipment); // idempotent by state
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch); // a dispatched shipment's stock is in Transit: nothing to release

        var now = DateTimeOffset.UtcNow;
        var before = Snapshot(shipment);
        var lines = shipment.Consignments.SelectMany(c => c.Lines).Where(l => l.Status == ConsignmentLineStatus.Active).ToList();
        var ctx = await PrepareAsync(shipment, lines.Select(l => l.StockTransferId), lines.Select(l => l.ProductId), lines.Select(l => l.Id), ct);

        foreach (var consignment in shipment.Consignments.Where(c => c.Status != ConsignmentStatus.Cancelled))
        {
            CancelConsignmentCore(ctx, consignment, $"Shipment cancelled: {text}", text, userId, now);
        }
        // FI-D58: send-back items planned on this return leg go back to open discrepancies at the branch.
        foreach (var b in shipment.SendBacks.Where(b => b.Status == SendBackStatus.Planned).ToList())
        {
            await SendBackRules.ReleaseAsync(db, b, userId, now, ct);
        }

        shipment.Status = ShipmentStatus.Cancelled;
        shipment.CancelledAt = now;
        shipment.CancelledByUserId = userId;
        shipment.CancellationReason = text;
        Touch(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentCancelled, AuditTargets.Shipment, shipment.Id, text, before, Snapshot(shipment));

        Idempotency.Record(db, userId, Idempotency.ShipmentCancel, idempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> CancelConsignmentAsync(Guid id, Guid consignmentId, string reason, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true, 300)!;

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        var consignment = shipment.Consignments.SingleOrDefault(c => c.Id == consignmentId)
            ?? throw new DomainValidationException("consignmentId", "This consignment is not on the shipment.");
        if (consignment.Status == ConsignmentStatus.Cancelled) return Finish(shipment); // idempotent by state, also on a cancelled shipment
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch);

        var now = DateTimeOffset.UtcNow;
        var lines = consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).ToList();
        var ctx = await PrepareAsync(shipment, lines.Select(l => l.StockTransferId), lines.Select(l => l.ProductId), lines.Select(l => l.Id), ct);

        CancelConsignmentCore(ctx, consignment, $"Consignment cancelled: {text}", text, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentCancelled, AuditTargets.Shipment, shipment.Id, text,
            null, new { shipmentNo = shipment.ShipmentNo, consignmentId = consignment.Id, consignment.ConsignmentNo, status = shipment.Status.ToString() });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    // ------------------------------------------------------------------ allocation

    public async Task<Shipment?> AllocateAsync(Guid id, AllocateShipmentInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (input.Quantity <= 0) throw new DomainValidationException("quantity", "Quantity must be greater than zero.");

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentAllocate, input.IdempotencyKey, ct) is { } existingId)
        {
            if (existingId != id) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different shipment.");
            return await LoadGraphAsync(id, ct) ?? throw ReplayHidden();
        }

        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsurePlannable(shipment);
        var source = await LoadSourceAsync(shipment, ct);
        await EnsureFitAsync("Shipments.Plan", source, ct);
        if (!source.IsActive) throw new DomainValidationException(SourceField, InvalidLocation);

        // The request line names its transfer (and, immutably once approved, its destination): header lock after the shipment lock, before any stock lock.
        var companyId = db.CompanyContext.RequireCompanyId();
        var route = await (from l in db.StockTransferLines.AsNoTracking()
                           join t in db.StockTransfers.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on l.TransferId equals t.Id
                           where l.CompanyId == companyId && l.Id == input.StockTransferLineId
                           select new { l.TransferId, l.ProductId, t.DestinationLocationId }).SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("stockTransferLineId", "Select a valid transfer request line.");
        var (transferId, productId) = (route.TransferId, route.ProductId);

        var ctx = await PrepareAsync(shipment, [transferId], [productId], [], ct, extraLocations: [route.DestinationLocationId]);
        var transfer = ctx.Transfers[transferId];
        var requestLine = transfer.Lines.Single(l => l.Id == input.StockTransferLineId);

        if (transfer.Status is not (StockTransferStatus.Approved or StockTransferStatus.PartiallyFulfilled))
        {
            throw new DomainValidationException("stockTransferLineId", $"This request is {transfer.Status}; only Approved or partially fulfilled requests can be allocated.");
        }
        if (transfer.SourceLocationId != shipment.SourceLocationId)
        {
            throw new DomainValidationException("stockTransferLineId", "Multi-pickup is not supported: this request's source location differs from the shipment's source location.");
        }
        if (transfer.DestinationLocationId == shipment.SourceLocationId)
        {
            throw new DomainValidationException("stockTransferLineId", "The request's destination is the shipment's source location.");
        }

        var (products, units) = await LoadProductsAndUnitsAsync([productId], [input.ProductUnitId], ct);
        var product = products[productId];
        var unit = RequireUnit(units, input.ProductUnitId, productId, "productUnitId", requireActive: true);
        var baseQty = ConvertEntered(unit, product, input.Quantity, "quantity");

        // FI-D56: find or create the consignment of this destination ON this vehicle (null = the destination's unassigned consignment), then the line.
        EnsureLegOnShipment(shipment, input.ShipmentVehicleId);
        var consignment = FindLiveConsignment(shipment, transfer.DestinationLocationId, input.ShipmentVehicleId);
        var line = consignment?.Lines.SingleOrDefault(l => l.Status == ConsignmentLineStatus.Active && l.StockTransferLineId == requestLine.Id);
        if (line is not null && line.ProductUnitId != unit.Id)
        {
            throw new DomainValidationException("productUnitId", $"This request line is already allocated in {line.UnitCode}; use the same unit.");
        }

        await EnsureCapacityAsync(ctx, requestLine, shipment.SourceLocationId, baseQty, product, "quantity", ct);

        var now = DateTimeOffset.UtcNow;
        var created = line is null;
        var newConsignment = consignment is null;
        if (consignment is null)
        {
            await EnsureLocationActiveAsync(transfer.DestinationLocationId, ct);
            consignment = await NewConsignmentAsync(shipment, transfer, input.ShipmentVehicleId, userId, now, ct);
        }

        var item = ctx.Items[(shipment.SourceLocationId, productId)];
        line = await AddToLineAsync(shipment, consignment, line, transfer, requestLine, productId, unit, input.Quantity, baseQty, userId, now, ct);

        // StockItem first (its row is locked), then the reservation / request line that the DB constraint reads against it.
        item.ReservedQuantity += baseQty;
        requestLine.AllocatedBaseQty += baseQty;

        Touch(consignment, userId, now);
        RecomputeConsignment(shipment, consignment, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);

        Audit(userId, correlationId, AuditActions.ShipmentAllocated, AuditTargets.Shipment, shipment.Id, null, null, new
        {
            shipmentNo = shipment.ShipmentNo, consignmentNo = consignment.ConsignmentNo, consignmentId = consignment.Id, consignmentLineId = line.Id,
            stockTransferId = transfer.Id, stockTransferLineId = requestLine.Id, productId, productUnitId = unit.Id,
            addedQty = input.Quantity, addedBaseQty = baseQty, allocatedBaseQty = line.AllocatedBaseQty, newLine = created,
        });
        // Only the first allocation to a destination plans a consignment; further allocations are not news.
        if (newConsignment) await NotifyConsignmentAsync(NotificationTypes.ShipmentPlanned, shipment, consignment, ["Shipments.View"], dedupOnce: true, ct);

        Idempotency.Record(db, userId, Idempotency.ShipmentAllocate, input.IdempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> ChangeAllocationAsync(Guid id, Guid consignmentLineId, ChangeAllocationInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (input.Quantity < 0) throw new DomainValidationException("quantity", "Quantity cannot be negative.");

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentAllocate, input.IdempotencyKey, ct) is { } existingId)
        {
            if (existingId != id) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different shipment.");
            return await LoadGraphAsync(id, ct) ?? throw ReplayHidden();
        }

        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading);
        var source = await LoadSourceAsync(shipment, ct);
        await EnsureFitAsync("Shipments.Plan", source, ct);

        var (consignment, line) = FindActiveLine(shipment, consignmentLineId);
        var ctx = await PrepareAsync(shipment, [line.StockTransferId], [line.ProductId], [line.Id], ct);
        var requestLine = ctx.Transfers[line.StockTransferId].Lines.Single(l => l.Id == line.StockTransferLineId);

        var (products, units) = await LoadProductsAndUnitsAsync([line.ProductId], [line.ProductUnitId], ct);
        var unit = RequireUnit(units, line.ProductUnitId, line.ProductId, "productUnitId", requireActive: false);
        var newBase = input.Quantity == 0 ? 0m : ConvertEntered(unit, products[line.ProductId], input.Quantity, "quantity");
        var delta = newBase - line.AllocatedBaseQty;
        // Reducing may use a since-deactivated unit; adding stock to the allocation needs an active one.
        if (delta > 0) RequireUnit(units, line.ProductUnitId, line.ProductId, "productUnitId", requireActive: true);

        var now = DateTimeOffset.UtcNow;
        string action;
        if (input.Quantity == 0)
        {
            if (line.LoadedBaseQty > 0) throw new DomainValidationException("quantity", "Unload this line before cancelling its allocation.");
            ReduceLine(ctx, line, 0m, "Allocation cancelled", userId, now);
            action = AuditActions.ShipmentAllocationCancelled;
        }
        else
        {
            if (newBase < line.LoadedBaseQty)
            {
                throw new DomainValidationException("quantity", $"{StockQuantity.Format(line.LoadedBaseQty)} is already loaded; unload before reducing below it.");
            }
            if (delta > 0) await EnsureCapacityAsync(ctx, requestLine, shipment.SourceLocationId, delta, products[line.ProductId], "quantity", ct);
            if (delta > 0) IncreaseLine(ctx, line, input.Quantity, newBase, now); else ReduceLine(ctx, line, input.Quantity, null, userId, now);
            action = AuditActions.ShipmentAllocationChanged;
        }

        Touch(consignment, userId, now);
        RecomputeConsignment(shipment, consignment, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, action, AuditTargets.Shipment, shipment.Id, null, null, new
        {
            shipmentNo = shipment.ShipmentNo, consignmentNo = consignment.ConsignmentNo, consignmentLineId = line.Id,
            stockTransferLineId = line.StockTransferLineId, enteredQty = line.EnteredQty, allocatedBaseQty = line.AllocatedBaseQty,
        });

        Idempotency.Record(db, userId, Idempotency.ShipmentAllocate, input.IdempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> MoveAllocationAsync(Guid id, Guid consignmentLineId, MoveAllocationInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (input.Quantity <= 0) throw new DomainValidationException("quantity", "Quantity must be greater than zero.");

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentAllocationMove, input.IdempotencyKey, ct) is { } existingId)
        {
            if (existingId != id) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different shipment.");
            return await LoadGraphAsync(id, ct) ?? throw ReplayHidden();
        }

        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading);
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        var (from, line) = FindActiveLine(shipment, consignmentLineId);
        EnsureLegOnShipment(shipment, input.ShipmentVehicleId);
        if (from.ShipmentVehicleId == input.ShipmentVehicleId)
        {
            throw new DomainValidationException("shipmentVehicleId", "The allocation is already on this vehicle.");
        }

        var target = FindLiveConsignment(shipment, from.DestinationLocationId, input.ShipmentVehicleId);
        var targetLine = target?.Lines.SingleOrDefault(l => l.Status == ConsignmentLineStatus.Active && l.StockTransferLineId == line.StockTransferLineId);
        var ctx = await PrepareAsync(shipment, [line.StockTransferId], [line.ProductId], targetLine is null ? [line.Id] : [line.Id, targetLine.Id], ct);
        var transfer = ctx.Transfers[line.StockTransferId];
        var requestLine = transfer.Lines.Single(l => l.Id == line.StockTransferLineId);

        var (products, units) = await LoadProductsAndUnitsAsync([line.ProductId], [line.ProductUnitId], ct);
        // The target line grows (or is created), so the unit must still be active, as for any allocation increase.
        var unit = RequireUnit(units, line.ProductUnitId, line.ProductId, "productUnitId", requireActive: true);
        ConvertEntered(unit, products[line.ProductId], input.Quantity, "quantity"); // decimals / storable checks
        var baseQty = input.Quantity * line.ConversionFactorToBase;               // the source line's own snapshot
        var movable = line.AllocatedBaseQty - line.LoadedBaseQty;
        if (baseQty > movable)
        {
            throw new DomainValidationException("quantity", line.LoadedBaseQty > 0
                ? $"Only {StockQuantity.Format(movable)} is not loaded yet; unload before moving more."
                : $"Only {StockQuantity.Format(movable)} is allocated on this line.");
        }
        if (targetLine is not null && targetLine.ProductUnitId != line.ProductUnitId)
        {
            throw new DomainValidationException("quantity", $"The target vehicle carries this request line in {targetLine.UnitCode}; change that allocation instead.");
        }

        var now = DateTimeOffset.UtcNow;
        // Release from the source line, then reserve on the target: StockItem.ReservedQuantity and the request's AllocatedBaseQty end where they started.
        ReduceLine(ctx, line, line.EnteredQty - input.Quantity, line.EnteredQty == input.Quantity ? "Allocation moved to another vehicle" : null, userId, now);
        if (target is null)
        {
            await EnsureLocationActiveAsync(from.DestinationLocationId, ct);
            target = await NewConsignmentAsync(shipment, transfer, input.ShipmentVehicleId, userId, now, ct);
        }
        ctx.Items[(shipment.SourceLocationId, line.ProductId)].ReservedQuantity += baseQty;
        requestLine.AllocatedBaseQty += baseQty;
        var moved = await AddToLineAsync(shipment, target, targetLine, transfer, requestLine, line.ProductId, unit, input.Quantity, baseQty, userId, now, ct,
            targetLine is null ? null : ctx.Reservations[targetLine.Id], snapshot: line);

        Touch(from, userId, now);
        Touch(target, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentAllocationMoved, AuditTargets.Shipment, shipment.Id, null,
            new { consignmentId = from.Id, consignmentNo = from.ConsignmentNo, consignmentLineId = line.Id, shipmentVehicleId = from.ShipmentVehicleId },
            new
            {
                shipmentNo = shipment.ShipmentNo, consignmentId = target.Id, consignmentNo = target.ConsignmentNo, consignmentLineId = moved.Id, shipmentVehicleId = input.ShipmentVehicleId,
                stockTransferLineId = line.StockTransferLineId, movedQty = input.Quantity, movedBaseQty = baseQty,
            });

        Idempotency.Record(db, userId, Idempotency.ShipmentAllocationMove, input.IdempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    // FI-D56: the live (non-cancelled) consignment of a destination on a vehicle; null vehicle = the destination's unassigned consignment.
    private static Consignment? FindLiveConsignment(Shipment shipment, Guid destinationLocationId, Guid? shipmentVehicleId) =>
        shipment.Consignments.SingleOrDefault(c => c.Status != ConsignmentStatus.Cancelled
            && c.DestinationLocationId == destinationLocationId && c.ShipmentVehicleId == shipmentVehicleId);

    private static void EnsureLegOnShipment(Shipment shipment, Guid? shipmentVehicleId)
    {
        if (shipmentVehicleId is { } legId && shipment.Vehicles.All(v => v.Id != legId))
        {
            throw new DomainValidationException("shipmentVehicleId", "This vehicle is not on the shipment.");
        }
    }

    private async Task<Consignment> NewConsignmentAsync(Shipment shipment, StockTransfer transfer, Guid? shipmentVehicleId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var numberBranch = shipment.BranchId is { } b
            ? await db.Branches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == b, ct) ?? await BranchRules.ResolveWorkingBranchAsync(db, ct)
            : await BranchRules.ResolveWorkingBranchAsync(db, ct);
        var consignment = new Consignment
        {
            CompanyId = shipment.CompanyId,
            Id = Guid.NewGuid(),
            ShipmentId = shipment.Id,
            ConsignmentNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Consignment, numberBranch, ct),
            DestinationLocationId = transfer.DestinationLocationId,
            DestinationBranchId = transfer.DestinationBranchId,
            ShipmentVehicleId = shipmentVehicleId,
            Status = ConsignmentStatus.Planned,
            CreatedAt = now,
            CreatedByUserId = userId,
        };
        db.Consignments.Add(consignment);
        if (!shipment.Consignments.Contains(consignment)) shipment.Consignments.Add(consignment); // fix-up normally did it already
        return consignment;
    }

    // Adds entered / base quantity to the request line's active line on the consignment (creating it with its reservation), and grows the reservation.
    // The caller moves StockItem.ReservedQuantity and the request's AllocatedBaseQty.
    private async Task<ConsignmentLine> AddToLineAsync(
        Shipment shipment, Consignment consignment, ConsignmentLine? line, StockTransfer transfer, StockTransferLine requestLine, Guid productId, ProductUnit unit,
        decimal enteredQty, decimal baseQty, Guid userId, DateTimeOffset now, CancellationToken ct, StockReservation? reservation = null, ConsignmentLine? snapshot = null)
    {
        if (line is null)
        {
            line = new ConsignmentLine
            {
                CompanyId = shipment.CompanyId,
                Id = Guid.NewGuid(),
                ConsignmentId = consignment.Id,
                StockTransferId = transfer.Id,
                StockTransferLineId = requestLine.Id,
                ProductId = productId,
                // A moved allocation keeps the unit snapshot of the line it came from; a fresh one snapshots the unit now.
                ProductUnitId = snapshot?.ProductUnitId ?? unit.Id,
                UnitId = snapshot?.UnitId ?? unit.UnitId,
                UnitCode = snapshot?.UnitCode ?? unit.Unit.ShortCode,
                ConversionFactorToBase = snapshot?.ConversionFactorToBase ?? unit.ConversionFactorToBase,
                EnteredQty = enteredQty,
                AllocatedBaseQty = baseQty,
                CreatedAt = now,
            };
            db.ConsignmentLines.Add(line);
            if (!consignment.Lines.Contains(line)) consignment.Lines.Add(line);
            db.StockReservations.Add(new StockReservation
            {
                CompanyId = shipment.CompanyId,
                Id = Guid.NewGuid(),
                SourceLocationId = shipment.SourceLocationId,
                ProductId = productId,
                BaseQty = baseQty,
                ConsignmentLineId = line.Id,
                CreatedAt = now,
                CreatedByUserId = userId,
            });
            return line;
        }

        line.EnteredQty += enteredQty;
        line.AllocatedBaseQty = line.EnteredQty * line.ConversionFactorToBase;
        line.UpdatedAt = now;
        reservation ??= await db.StockReservations.SingleAsync(r => r.ConsignmentLineId == line.Id && r.Status == StockReservationStatus.Active, ct);
        reservation.BaseQty += baseQty;
        return line;
    }

    public Task<Shipment?> CancelAllocationAsync(Guid id, Guid consignmentLineId, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        ChangeAllocationAsync(id, consignmentLineId, new ChangeAllocationInput(0m), userId, correlationId, ct);

    // ------------------------------------------------------------------ legs and loading

    public async Task<Shipment?> AssignVehicleAsync(Guid id, Guid consignmentId, Guid? shipmentVehicleId, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading);
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        var consignment = FindConsignment(shipment, consignmentId);
        EnsureLegOnShipment(shipment, shipmentVehicleId);
        // FI-D56: one live consignment per destination per vehicle; never merge implicitly (consignment numbers stay stable) - move allocations instead.
        if (shipmentVehicleId != consignment.ShipmentVehicleId
            && FindLiveConsignment(shipment, consignment.DestinationLocationId, shipmentVehicleId) is { } clash)
        {
            throw new DomainValidationException("shipmentVehicleId", shipmentVehicleId is null
                ? $"{clash.ConsignmentNo} is already the unassigned consignment for this destination; move the allocations instead."
                : $"This vehicle already carries {clash.ConsignmentNo} for the same destination; move the allocations to it instead.");
        }

        var now = DateTimeOffset.UtcNow;
        consignment.ShipmentVehicleId = shipmentVehicleId;
        Touch(consignment, userId, now);
        RecomputeConsignment(shipment, consignment, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentVehicleAssigned, AuditTargets.Shipment, shipment.Id, null, null,
            new { shipmentNo = shipment.ShipmentNo, consignmentId = consignment.Id, consignment.ConsignmentNo, shipmentVehicleId, consignmentStatus = consignment.Status.ToString() });
        if (shipmentVehicleId is not null) await NotifyConsignmentAsync(NotificationTypes.ShipmentVehicleAssigned, shipment, consignment, ["Shipments.View"], dedupOnce: false, ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> SetExpectedArrivalAsync(Guid id, Guid consignmentId, DateTimeOffset? expectedArrivalAt, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch, ShipmentStatus.Dispatched, ShipmentStatus.PartiallyDelivered);
        await EnsureFitAsync("Shipments.Plan", await LoadSourceAsync(shipment, ct), ct);

        var consignment = FindConsignment(shipment, consignmentId);
        if (consignment.Status is not (ConsignmentStatus.Planned or ConsignmentStatus.Loaded or ConsignmentStatus.InTransit) || consignment.ArrivedAt is not null)
        {
            throw new DomainValidationException("expectedArrivalAt", "The expected arrival can only change until the consignment has arrived.");
        }
        if (expectedArrivalAt is { } eta && consignment.DispatchedAt is { } dispatched && eta < dispatched)
        {
            throw new DomainValidationException("expectedArrivalAt", "The expected arrival cannot be before the dispatch time.");
        }
        // A new estimate is about the future; a minute of grace covers clock skew between the browser and the server.
        if (expectedArrivalAt is { } future && future < DateTimeOffset.UtcNow.AddMinutes(-1))
        {
            throw new DomainValidationException("expectedArrivalAt", "The expected arrival cannot be in the past.");
        }
        if (consignment.ExpectedArrivalAt == expectedArrivalAt) return shipment;

        var now = DateTimeOffset.UtcNow;
        var before = new { expectedArrivalAt = consignment.ExpectedArrivalAt };
        consignment.ExpectedArrivalAt = expectedArrivalAt;
        Touch(consignment, userId, now);
        Touch(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentEtaChanged, AuditTargets.Shipment, shipment.Id, null, before,
            new { shipmentNo = shipment.ShipmentNo, consignmentId = consignment.Id, consignment.ConsignmentNo, expectedArrivalAt });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public Task<Shipment?> CreateReturnLegAsync(Guid outboundConsignmentId, string? idempotencyKey, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        CreateReturnLegCoreAsync(outboundConsignmentId, idempotencyKey, "Shipments.Plan", false, userId, correlationId, ct);

    /// <summary>FI-D58: a send-back may open the van's return leg on the receiver's StockTransfers.Receive fit (owner decision); planners use Shipments.Plan.</summary>
    internal Task<Shipment?> OpenReturnLegForSendBackAsync(Guid outboundConsignmentId, Guid userId, string? correlationId, CancellationToken ct) =>
        CreateReturnLegCoreAsync(outboundConsignmentId, null, "StockTransfers.Receive", true, userId, correlationId, ct);

    private async Task<Shipment?> CreateReturnLegCoreAsync(Guid outboundConsignmentId, string? idempotencyKey, string fitCode, bool joinAmbient, Guid userId, string? correlationId, CancellationToken ct)
    {
        await using var transaction = await StockLocks.BeginOrJoinAsync(db, ct, joinAmbient);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentReturnLeg, idempotencyKey, ct) is { } existingId)
        {
            return await LoadGraphAsync(existingId, ct) ?? throw ReplayHidden();
        }

        // The outbound consignment is read by id (Consignments carry no Branch filter); the authority here is the destination's plan fit.
        var outbound = await db.Consignments.AsNoTracking().Where(c => c.Id == outboundConsignmentId)
            .Select(c => new { c.ShipmentId, c.DestinationLocationId, c.ShipmentVehicleId, c.ArrivedAt, c.Status }).SingleOrDefaultAsync(ct);
        if (outbound is null || outbound.Status == ConsignmentStatus.Cancelled) return null;
        if (!await StockLocks.LockShipmentAsync(db, outbound.ShipmentId, ct)) return null;

        StockLocation destination;
        Guid? effectiveBranch;
        try
        {
            (destination, effectiveBranch) = await ResolveSourceAsync(outbound.DestinationLocationId, ct);
            await EnsureFitAsync(fitCode, destination, ct);
        }
        catch (DomainValidationException)
        {
            return null; // not plannable from the caller's branch: no existence leak
        }

        if (outbound.ShipmentVehicleId is not { } legId) throw new DomainValidationException("consignmentId", "This consignment has no vehicle to load a return on.");
        if (outbound.ArrivedAt is null) throw new DomainValidationException("consignmentId", "Mark the consignment arrived before loading a return on its vehicle.");

        // One return per outbound leg (FI-D57): opening it again answers the same return shipment; one the caller cannot read is a neutral 404.
        var live = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(s => s.ReturnOfShipmentVehicleId == legId && s.Status != ShipmentStatus.Cancelled).Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct);
        if (live is { } liveId) return await LoadGraphAsync(liveId, ct);

        var origin = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]).Include(s => s.Vehicles)
            .SingleAsync(s => s.Id == outbound.ShipmentId, ct);
        var leg = origin.Vehicles.Single(v => v.Id == legId);
        if (leg.VehicleId is { } vid)
        {
            var companyId = db.CompanyContext.RequireCompanyId();
            var active = await db.Vehicles.AsNoTracking().AnyAsync(v => v.CompanyId == companyId && v.Id == vid && v.IsActive, ct);
            if (!active) throw new DomainValidationException("consignmentId", "This vehicle is no longer active.");
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [destination.Id], ct);
        var now = DateTimeOffset.UtcNow;
        var shipment = new Shipment
        {
            Id = Guid.NewGuid(),
            ShipmentNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Shipment, branch, ct),
            BranchId = effectiveBranch,
            SourceLocationId = destination.Id,
            Status = ShipmentStatus.Draft,
            TransportMode = origin.TransportMode,
            TransportVia = origin.TransportVia,
            ProviderName = origin.ProviderName,
            ProviderContact = origin.ProviderContact,
            TransportReference = origin.TransportReference,
            Notes = $"Return of {origin.ShipmentNo}",
            ReturnOfShipmentVehicleId = legId,
            CreatedAt = now,
            CreatedByUserId = userId,
        };
        db.Shipments.Add(shipment);
        // FI-D57: the van is the one at the door, whatever branch it is assigned to (the normal own-fleet scope rule is for planning new trips).
        var row = new ShipmentVehicle
        {
            CompanyId = shipment.CompanyId,
            Id = Guid.NewGuid(),
            ShipmentId = shipment.Id,
            Sequence = 1,
            VehicleId = leg.VehicleId,
            ExternalVehicleNumber = leg.ExternalVehicleNumber,
            ExternalDescription = leg.ExternalDescription,
            DriverName = leg.DriverName,
            DriverPhone = leg.DriverPhone,
            CreatedAt = now,
        };
        db.ShipmentVehicles.Add(row);
        Audit(userId, correlationId, AuditActions.ShipmentReturnLegCreated, AuditTargets.Shipment, shipment.Id, null, null, new
        {
            shipmentNo = shipment.ShipmentNo, returnOfShipmentId = origin.Id, returnOfShipmentNo = origin.ShipmentNo, returnOfShipmentVehicleId = legId,
            outboundConsignmentId, sourceLocationId = destination.Id, row.VehicleId, row.ExternalVehicleNumber,
        });

        Idempotency.Record(db, userId, Idempotency.ShipmentReturnLeg, idempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return await LoadGraphAsync(shipment.Id, ct);
    }

    public async Task<Shipment?> SetCratesOutAsync(Guid id, Guid consignmentId, int? cratesOut, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (cratesOut is < 0) throw new DomainValidationException("cratesOut", "Crates cannot be negative.");

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch);
        var code = await StockLocationRules.HasCompanyLevelAsync(permissions, "Shipments.Plan", ct) ? "Shipments.Plan"
            : await StockLocationRules.HasCompanyLevelAsync(permissions, "Shipments.Load", ct) ? "Shipments.Load" : "Shipments.Plan";
        await EnsureFitAsync(code, await LoadSourceAsync(shipment, ct), ct);

        var consignment = FindConsignment(shipment, consignmentId);
        if (consignment.CratesOut == cratesOut) return shipment;
        var now = DateTimeOffset.UtcNow;
        var before = new { cratesOut = consignment.CratesOut };
        consignment.CratesOut = cratesOut;
        Touch(consignment, userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentCratesChanged, AuditTargets.Consignment, consignment.Id, null, before,
            new { shipmentNo = shipment.ShipmentNo, consignment.ConsignmentNo, cratesOut, cratesBack = consignment.CratesBack });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    public async Task<Shipment?> LoadAsync(Guid id, Guid consignmentId, LoadConsignmentInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (input.Lines is null || input.Lines.Count == 0) throw new DomainValidationException("lines", "Enter the loaded quantity of at least one line.");
        for (var i = 0; i < input.Lines.Count; i++)
        {
            if (input.Lines[i].LoadedQuantity < 0) throw new DomainValidationException($"lines[{i}].loadedQuantity", "Loaded quantity cannot be negative.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentLoad, input.IdempotencyKey, ct) is { } existingId)
        {
            if (existingId != id) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different shipment.");
            return await LoadGraphAsync(id, ct) ?? throw ReplayHidden();
        }

        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading, ShipmentStatus.ReadyToDispatch);
        await EnsureFitAsync("Shipments.Load", await LoadSourceAsync(shipment, ct), ct);

        var consignment = FindConsignment(shipment, consignmentId);
        var active = consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).ToDictionary(l => l.Id);

        var seen = new HashSet<Guid>();
        var (_, units) = await LoadProductsAndUnitsAsync(active.Values.Select(l => l.ProductId), active.Values.Select(l => l.ProductUnitId), ct);
        var updates = new List<(ConsignmentLine Line, decimal Base)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!active.TryGetValue(li.ConsignmentLineId, out var line))
            {
                throw new DomainValidationException($"lines[{i}].consignmentLineId", "This line is not an active line of the consignment.");
            }
            if (!seen.Add(line.Id)) throw new DomainValidationException($"lines[{i}].consignmentLineId", "This line appears more than once.");

            var unit = units[line.ProductUnitId];
            StockQuantity.EnsureEnteredDecimals(li.LoadedQuantity, unit.Unit.DecimalPlaces, unit.Label ?? unit.Unit.Name, $"lines[{i}].loadedQuantity");
            var baseQty = li.LoadedQuantity == line.EnteredQty ? line.AllocatedBaseQty : li.LoadedQuantity * line.ConversionFactorToBase;
            StockQuantity.EnsureStorable(baseQty, $"lines[{i}].loadedQuantity");
            if (baseQty > line.AllocatedBaseQty)
            {
                throw new DomainValidationException($"lines[{i}].loadedQuantity",
                    $"Cannot load more than was allocated ({StockQuantity.Format(line.EnteredQty)} {line.UnitCode}).");
            }
            updates.Add((line, baseQty));
        }

        var now = DateTimeOffset.UtcNow;
        var before = new { status = shipment.Status.ToString(), consignmentStatus = consignment.Status.ToString() };
        foreach (var (line, baseQty) in updates)
        {
            line.LoadedBaseQty = baseQty;
            line.UpdatedAt = now;
        }

        Touch(consignment, userId, now);
        RecomputeConsignment(shipment, consignment, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentLoaded, AuditTargets.Shipment, shipment.Id, null, before, new
        {
            shipmentNo = shipment.ShipmentNo, status = shipment.Status.ToString(), consignmentId = consignment.Id, consignment.ConsignmentNo,
            consignmentStatus = consignment.Status.ToString(),
            lines = updates.Select(u => new { consignmentLineId = u.Line.Id, loadedBaseQty = u.Line.LoadedBaseQty }).ToList(),
        });
        if (consignment.Status == ConsignmentStatus.Loaded) await NotifyConsignmentAsync(NotificationTypes.ConsignmentLoaded, shipment, consignment, ["Shipments.View"], dedupOnce: true, ct);

        Idempotency.Record(db, userId, Idempotency.ShipmentLoad, input.IdempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    // ------------------------------------------------------------------ dispatch (FI-D34)

    public async Task<Shipment?> DispatchAsync(Guid id, DispatchShipmentInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ShipmentDispatch, input.IdempotencyKey, ct) is { } existingId)
        {
            if (existingId != id) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different shipment.");
            return await LoadGraphAsync(id, ct) ?? throw ReplayHidden();
        }

        var shipment = await LockAndLoadAsync(id, ct);
        if (shipment is null) return null;
        EnsureStatus(shipment, ShipmentStatus.ReadyToDispatch);
        await EnsureFitAsync("StockTransfers.Dispatch", await LoadSourceAsync(shipment, ct), ct);

        var consignments = shipment.Consignments.Where(c => c.Status == ConsignmentStatus.Loaded).OrderBy(c => c.ConsignmentNo, StringComparer.Ordinal).ToList();
        var lines = consignments.SelectMany(c => c.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).OrderBy(l => l.CreatedAt)).ToList();
        var sendBacks = shipment.SendBacks.Where(b => b.Status == SendBackStatus.Planned).ToList();
        if (lines.Count == 0 && sendBacks.Count == 0) throw new DomainValidationException("status", "Nothing is loaded on this shipment.");
        if (lines.Count == 0)
        {
            // FI-D58: send-back items only - they are already in Transit, so leaving moves no stock.
            var leftAt = DateTimeOffset.UtcNow;
            var was = Snapshot(shipment);
            foreach (var b in sendBacks) { b.Status = SendBackStatus.InTransit; b.DispatchedAt = leftAt; }
            shipment.Status = ShipmentStatus.Dispatched;
            shipment.DispatchedAt = leftAt;
            shipment.DispatchedByUserId = userId;
            Touch(shipment, userId, leftAt);
            Audit(userId, correlationId, AuditActions.ShipmentDispatched, AuditTargets.Shipment, shipment.Id, null, was, new
            {
                shipmentNo = shipment.ShipmentNo, status = shipment.Status.ToString(), sendBacks = sendBacks.Select(b => b.Id).ToList(),
            });
            Idempotency.Record(db, userId, Idempotency.ShipmentDispatch, input.IdempotencyKey, shipment.Id);
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Finish(shipment);
        }

        var companyId = db.CompanyContext.RequireCompanyId();
        var transit = await db.StockLocations.AsNoTracking().SingleOrDefaultAsync(l => l.CompanyId == companyId && l.LocationType == StockLocationType.Transit, ct)
            ?? throw new InvalidOperationException("The company has no Transit location.");
        var ctx = await PrepareAsync(shipment, lines.Select(l => l.StockTransferId), lines.Select(l => l.ProductId), lines.Select(l => l.Id), ct, transitLocationId: transit.Id);

        // Re-read under the location lock: a deactivation committed in between is seen here.
        if (!(await LoadSourceAsync(shipment, ct)).IsActive) throw new DomainValidationException(SourceField, InvalidLocation);
        foreach (var transfer in ctx.Transfers.Values)
        {
            if (transfer.Status is not (StockTransferStatus.Approved or StockTransferStatus.PartiallyFulfilled))
            {
                throw new DomainValidationException("status", $"Request {transfer.TransferNo} is {transfer.Status}; it can no longer be dispatched.");
            }
        }

        // The request line's single dispatch snapshot is kept in BASE units (factor 1) so DispatchedQty x DispatchFactor = DispatchedBaseQty holds across shipments in different units.
        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var baseUnits = await db.ProductUnits.Include(u => u.Unit).Where(u => productIds.Contains(u.ProductId) && u.IsBaseUnit).ToDictionaryAsync(u => u.ProductId, ct);

        var now = DateTimeOffset.UtcNow;
        var before = Snapshot(shipment);
        var dispatched = new List<object>();

        foreach (var consignment in consignments)
        {
            foreach (var line in consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).OrderBy(l => l.CreatedAt).ToList())
            {
                var transfer = ctx.Transfers[line.StockTransferId];
                var requestLine = transfer.Lines.Single(l => l.Id == line.StockTransferLineId);
                var item = ctx.Items[(shipment.SourceLocationId, line.ProductId)];
                var transitItem = ctx.Items[(transit.Id, line.ProductId)];
                var reservation = ctx.Reservations.GetValueOrDefault(line.Id)
                    ?? throw new InvalidOperationException($"Consignment line {line.Id} has no active reservation.");

                var allocated = line.AllocatedBaseQty;
                var loaded = line.LoadedBaseQty;
                var remainder = allocated - loaded;
                if (loaded > allocated || allocated > item.ReservedQuantity || remainder > requestLine.AllocatedBaseQty)
                {
                    throw new InvalidOperationException($"Reservation bookkeeping for consignment line {line.Id} is inconsistent (reserved {item.ReservedQuantity}, request allocated {requestLine.AllocatedBaseQty}, allocated {allocated}, loaded {loaded}).");
                }

                // Reservation: shrink to the loaded quantity and consume it; the remainder is released (StockItem and request allocation).
                item.ReservedQuantity -= allocated;
                requestLine.AllocatedBaseQty -= remainder;
                ctx.Reservations.Remove(line.Id);

                if (loaded == 0)
                {
                    reservation.Status = StockReservationStatus.Released;
                    reservation.ReleasedAt = now;
                    reservation.ReleasedByUserId = userId;
                    reservation.ReleaseReason = "Not loaded at dispatch.";
                    line.Status = ConsignmentLineStatus.Cancelled;
                    line.CancelledAt = now;
                    line.EnteredQty = 0;
                    line.AllocatedBaseQty = 0;
                    line.UpdatedAt = now;
                    dispatched.Add(new { consignmentLineId = line.Id, line.ProductId, dispatchedBaseQty = 0m, releasedBaseQty = remainder });
                    continue;
                }

                // Defensive: the API only marks a consignment Loaded when every line is fully loaded (RecomputeConsignment), so a partial
                // load cannot reach here today. If it ever does, the loaded quantity must be whole in the line's unit — never round it.
                if (loaded != allocated && loaded % line.ConversionFactorToBase != 0)
                {
                    throw new DomainValidationException("status", $"Loaded quantity {StockQuantity.Format(loaded)} for {line.UnitCode} line {line.Id} is not a whole number of {line.UnitCode}.");
                }

                reservation.BaseQty = loaded; // shrink to the loaded quantity before consuming (stays > 0: CK_StockReservations_BaseQty_Positive)
                reservation.Status = StockReservationStatus.Consumed;
                reservation.ConsumedAt = now;

                var enteredQty = loaded == allocated ? line.EnteredQty : loaded / line.ConversionFactorToBase;
                var draws = await StockPosting.MoveFifoAsync(db, item, transitItem, loaded,
                    shortBy => new DomainValidationException("status", $"Batch stock is short by {StockQuantity.Format(shortBy)} at the source for {line.UnitCode} line {line.Id}."), ct);
                foreach (var draw in draws)
                {
                    db.StockTransferLineBatches.Add(new StockTransferLineBatch
                    {
                        CompanyId = shipment.CompanyId,
                        Id = Guid.NewGuid(),
                        LineId = requestLine.Id,
                        ConsignmentLineId = line.Id,
                        PurchaseBatchId = draw.Batch.Id,
                        DispatchedBaseQty = draw.QtyBaseUnits,
                        UnitCost = draw.UnitCost,
                    });
                    var entered = draws.Count == 1 ? enteredQty : (decimal?)null;
                    db.StockMovements.Add(LedgerRow(userId, shipment, consignment, transfer, requestLine, line, StockMovementType.TransferOut, shipment.SourceLocationId, draw.Batch.Id, -draw.QtyBaseUnits, entered));
                    db.StockMovements.Add(LedgerRow(userId, shipment, consignment, transfer, requestLine, line, StockMovementType.TransferIn, transit.Id, draw.Batch.Id, draw.QtyBaseUnits, entered));
                }

                requestLine.DispatchedBaseQty += loaded;
                var baseUnit = baseUnits[line.ProductId];
                requestLine.DispatchProductUnitId = baseUnit.Id;
                requestLine.DispatchUnitId = baseUnit.UnitId;
                requestLine.DispatchUnitCode = baseUnit.Unit.ShortCode;
                requestLine.DispatchFactor = baseUnit.ConversionFactorToBase;
                requestLine.DispatchedQty = requestLine.DispatchedBaseQty / baseUnit.ConversionFactorToBase;
                line.EnteredQty = enteredQty;
                line.AllocatedBaseQty = loaded;
                line.LoadedBaseQty = loaded;
                line.DispatchedBaseQty = loaded;
                line.UpdatedAt = now;
                dispatched.Add(new { consignmentLineId = line.Id, line.ProductId, dispatchedBaseQty = loaded, releasedBaseQty = remainder });
            }

            consignment.Status = ConsignmentStatus.InTransit;
            consignment.DispatchedAt = now;
            Touch(consignment, userId, now);
        }

        // Request status (separate from the shipment): Fulfilled once Dispatched + Closed covers every line.
        foreach (var transfer in ctx.Transfers.Values)
        {
            transfer.Status = transfer.Lines.All(l => l.DispatchedBaseQty + l.ClosedBaseQty >= l.RequestedBaseQty)
                ? StockTransferStatus.Fulfilled
                : StockTransferStatus.PartiallyFulfilled;
            // The request's DispatchedAt / DispatchedByUserId belong to the legacy Dispatched status only (CK_StockTransfers_Status_Dispatch); shipment dispatch stamps live on the shipment.
        }

        foreach (var b in sendBacks) { b.Status = SendBackStatus.InTransit; b.DispatchedAt = now; } // FI-D58: riding along, no stock moves
        shipment.Status = ShipmentStatus.Dispatched;
        shipment.DispatchedAt = now;
        shipment.DispatchedByUserId = userId;
        Touch(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.ShipmentDispatched, AuditTargets.Shipment, shipment.Id, null, before, new
        {
            shipmentNo = shipment.ShipmentNo, status = shipment.Status.ToString(), transitLocationId = transit.Id, sendBacks = sendBacks.Select(b => b.Id).ToList(),
            requests = ctx.Transfers.Values.Select(t => new { t.Id, t.TransferNo, status = t.Status.ToString() }).ToList(),
            lines = dispatched,
        });
        foreach (var c in consignments) await NotifyConsignmentAsync(NotificationTypes.ShipmentDispatched, shipment, c, ["StockTransfers.View", "Shipments.View"], dedupOnce: true, ct);
        // The dispatch action closes once nothing approved remains undispatched (the request is Fulfilled).
        foreach (var transfer in ctx.Transfers.Values.Where(t => t.Status == StockTransferStatus.Fulfilled))
        {
            await notifications.CloseAsync(transfer.Id, ct, NotificationActionTypes.TransferDispatch);
        }

        Idempotency.Record(db, userId, Idempotency.ShipmentDispatch, input.IdempotencyKey, shipment.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(shipment);
    }

    private static StockMovement LedgerRow(
        Guid userId, Shipment shipment, Consignment consignment, StockTransfer transfer, StockTransferLine requestLine, ConsignmentLine line,
        StockMovementType type, Guid locationId, Guid batchId, decimal signedQty, decimal? entered)
    {
        var movement = StockTransferService.Movement(userId, transfer, requestLine, type, locationId, batchId, signedQty, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, entered, null);
        movement.Notes = $"{shipment.ShipmentNo} / {consignment.ConsignmentNo}";
        return movement;
    }

    // ------------------------------------------------------------------ reservation release

    public async Task<StockReservation?> ReleaseReservationAsync(Guid reservationId, string reason, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true, 300)!;

        var companyId = db.CompanyContext.RequireCompanyId();
        var route = await (from r in db.StockReservations.AsNoTracking()
                           join l in db.ConsignmentLines.AsNoTracking() on r.ConsignmentLineId equals l.Id
                           join c in db.Consignments.AsNoTracking() on l.ConsignmentId equals c.Id
                           where r.CompanyId == companyId && r.Id == reservationId
                           select new { c.ShipmentId, LineId = l.Id }).SingleOrDefaultAsync(ct);
        if (route is null) return null;

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var shipment = await LockAndLoadAsync(route.ShipmentId, ct);
        if (shipment is null) return null; // outside the caller's source scope
        await EnsureFitAsync("Reservations.Release", await LoadSourceAsync(shipment, ct), ct);

        var reservation = await db.StockReservations.SingleAsync(r => r.Id == reservationId, ct);
        if (reservation.Status == StockReservationStatus.Released) return reservation; // idempotent by state
        if (reservation.Status != StockReservationStatus.Active)
        {
            throw new DomainValidationException("status", $"This reservation is {reservation.Status}; only an Active reservation can be released.");
        }

        var consignment = shipment.Consignments.Single(c => c.Lines.Any(l => l.Id == route.LineId));
        var line = consignment.Lines.Single(l => l.Id == route.LineId);
        var ctx = await PrepareAsync(shipment, [line.StockTransferId], [line.ProductId], [line.Id], ct);

        var now = DateTimeOffset.UtcNow;
        ReduceLine(ctx, line, 0m, text, userId, now, force: true);
        Touch(consignment, userId, now);
        RecomputeConsignment(shipment, consignment, userId, now);
        Touch(shipment, userId, now);
        RecomputeShipment(shipment, userId, now);
        Audit(userId, correlationId, AuditActions.StockReservationReleased, AuditTargets.StockReservation, reservation.Id, text,
            new { status = StockReservationStatus.Active.ToString() },
            new { status = reservation.Status.ToString(), shipmentNo = shipment.ShipmentNo, consignmentLineId = line.Id, reservation.ProductId, reservation.SourceLocationId });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return reservation;
    }

    // ------------------------------------------------------------------ allocation core (caller holds every lock)

    private sealed class Ctx
    {
        public required Shipment Shipment { get; init; }
        public required Dictionary<Guid, StockTransfer> Transfers { get; init; }
        public required IReadOnlyDictionary<(Guid LocationId, Guid ProductId), StockItem> Items { get; init; }
        public required Dictionary<Guid, StockReservation> Reservations { get; init; }
    }

    private async Task<Ctx> PrepareAsync(
        Shipment shipment, IEnumerable<Guid> transferIds, IEnumerable<Guid> productIds, IEnumerable<Guid> lineIds, CancellationToken ct,
        IEnumerable<Guid>? extraLocations = null, Guid? transitLocationId = null)
    {
        var tids = transferIds.Distinct().Order().ToList();
        foreach (var tid in tids) await StockLocks.LockTransferAsync(db, tid, ct);

        // The Branch filter would hide a request of another creating branch; the planner's authority is the source-location fit already checked.
        var transfers = await db.StockTransfers.IgnoreQueryFilters([BranchQueryFilter.Name]).Include(t => t.Lines)
            .Where(t => tids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);

        var pids = productIds.Distinct().ToList();
        await StockLocks.LockProductsKeyShareAsync(db, pids, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [shipment.SourceLocationId, .. extraLocations ?? [], .. transitLocationId is { } t ? new[] { t } : []], ct);
        var keys = pids.Select(p => (shipment.SourceLocationId, p)).ToList();
        if (transitLocationId is { } transit) keys.AddRange(pids.Select(p => (transit, p)));
        var items = await StockLocks.EnsureAndLockStockItemsAsync(db, keys, ct);

        var lids = lineIds.Distinct().ToList();
        var reservations = lids.Count == 0
            ? new Dictionary<Guid, StockReservation>()
            : await db.StockReservations.Where(r => lids.Contains(r.ConsignmentLineId) && r.Status == StockReservationStatus.Active).ToDictionaryAsync(r => r.ConsignmentLineId, ct);

        return new Ctx { Shipment = shipment, Transfers = transfers, Items = items, Reservations = reservations };
    }

    // limits: base <= request remaining (Requested - Closed - Dispatched - (Allocated - Dispatched)) and <= available (on hand - reserved, under the lock).
    private async Task EnsureCapacityAsync(Ctx ctx, StockTransferLine requestLine, Guid sourceLocation, decimal baseQty, Product product, string field, CancellationToken ct)
    {
        var remaining = requestLine.RequestedBaseQty - requestLine.ClosedBaseQty - requestLine.DispatchedBaseQty - (requestLine.AllocatedBaseQty - requestLine.DispatchedBaseQty);
        var unitCode = product.BaseUnit.ShortCode;
        if (baseQty > remaining)
        {
            throw new DomainValidationException(field, $"Only {StockQuantity.Format(Math.Max(0, remaining))} {unitCode} of this request line remains to be allocated.");
        }

        var shortage = await StockAvailability.FindShortageAsync(db, ctx.Items, [new StockAvailability.Requirement(sourceLocation, product.Id, baseQty)], ct);
        if (shortage is { } s)
        {
            throw new DomainValidationException(field, $"Only {StockQuantity.Format(Math.Max(0, s.Available))} {unitCode} of {product.Name} is available at the source (stock on hand less reserved).");
        }
    }

    private static void IncreaseLine(Ctx ctx, ConsignmentLine line, decimal newEntered, decimal newBase, DateTimeOffset now)
    {
        var delta = newBase - line.AllocatedBaseQty;
        var item = ctx.Items[(ctx.Shipment.SourceLocationId, line.ProductId)];
        var requestLine = ctx.Transfers[line.StockTransferId].Lines.Single(l => l.Id == line.StockTransferLineId);

        item.ReservedQuantity += delta;
        requestLine.AllocatedBaseQty += delta;
        ctx.Reservations[line.Id].BaseQty = newBase;
        line.EnteredQty = newEntered;
        line.AllocatedBaseQty = newBase;
        line.UpdatedAt = now;
    }

    /// <summary>Reduces a line's allocation to <paramref name="newEntered"/> (0 cancels the line and releases its reservation). StockItem first, then
    /// the reservation, then the request line; Loaded is zeroed on cancel only when <paramref name="force"/> (shipment/consignment cancel, release).</summary>
    private void ReduceLine(Ctx ctx, ConsignmentLine line, decimal newEntered, string? releaseReason, Guid userId, DateTimeOffset now, bool force = false)
    {
        var newBase = newEntered * line.ConversionFactorToBase;
        var delta = line.AllocatedBaseQty - newBase;
        var item = ctx.Items[(ctx.Shipment.SourceLocationId, line.ProductId)];
        var requestLine = ctx.Transfers[line.StockTransferId].Lines.Single(l => l.Id == line.StockTransferLineId);
        var reservation = ctx.Reservations.GetValueOrDefault(line.Id)
            ?? throw new InvalidOperationException($"Consignment line {line.Id} has no active reservation.");

        if (delta > item.ReservedQuantity || delta > requestLine.AllocatedBaseQty)
        {
            throw new InvalidOperationException($"Reservation bookkeeping for consignment line {line.Id} is inconsistent (reserved {item.ReservedQuantity}, request allocated {requestLine.AllocatedBaseQty}, releasing {delta}).");
        }

        item.ReservedQuantity -= delta;
        requestLine.AllocatedBaseQty -= delta;

        if (newEntered == 0)
        {
            reservation.Status = StockReservationStatus.Released;
            reservation.ReleasedAt = now;
            reservation.ReleasedByUserId = userId;
            reservation.ReleaseReason = releaseReason;
            line.Status = ConsignmentLineStatus.Cancelled;
            line.CancelledAt = now;
            line.EnteredQty = 0;
            line.AllocatedBaseQty = 0;
            line.LoadedBaseQty = 0;
            ctx.Reservations.Remove(line.Id);
        }
        else
        {
            reservation.BaseQty = newBase;
            line.EnteredQty = newEntered;
            line.AllocatedBaseQty = newBase;
        }
        line.UpdatedAt = now;
    }

    private void CancelConsignmentCore(Ctx ctx, Consignment consignment, string releaseReason, string reason, Guid userId, DateTimeOffset now)
    {
        foreach (var line in consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).ToList())
        {
            ReduceLine(ctx, line, 0m, releaseReason, userId, now, force: true);
        }
        consignment.Status = ConsignmentStatus.Cancelled;
        consignment.LoadedAt = null;
        consignment.LoadedByUserId = null;
        consignment.CancelledAt = now;
        consignment.CancelledByUserId = userId;
        consignment.CancellationReason = reason;
        consignment.UpdatedAt = now;
        consignment.UpdatedByUserId = userId;
    }

    // ------------------------------------------------------------------ status recomputation (pure functions of the plan + loading)

    private static bool LegSatisfied(Shipment shipment, Consignment c) =>
        shipment.TransportVia == TransportVia.OwnFleet ? c.ShipmentVehicleId is not null : !string.IsNullOrWhiteSpace(shipment.ProviderName);

    /// <summary>FI-D29 per-mode reference rule: Road = a vehicle number (a vehicle on the shipment, external or own) or a reference; every other mode needs its reference.</summary>
    public static bool ReferenceValid(Shipment shipment) =>
        !string.IsNullOrWhiteSpace(shipment.TransportReference)
        || (shipment.TransportMode == TransportMode.Road && shipment.Vehicles.Count > 0);

    private static void RecomputeConsignment(Shipment shipment, Consignment c, Guid userId, DateTimeOffset now)
    {
        if (c.Status == ConsignmentStatus.Cancelled) return;
        var active = c.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).ToList();
        var full = active.Count > 0 && active.All(l => l.LoadedBaseQty == l.AllocatedBaseQty);
        if (full && LegSatisfied(shipment, c))
        {
            if (c.Status != ConsignmentStatus.Loaded)
            {
                c.Status = ConsignmentStatus.Loaded;
                c.LoadedAt = now;
                c.LoadedByUserId = userId;
            }
        }
        else if (c.Status == ConsignmentStatus.Loaded)
        {
            c.Status = ConsignmentStatus.Planned;
            c.LoadedAt = null;
            c.LoadedByUserId = null;
        }
    }

    /// <summary>FI-D58: the same planning-status rule for callers outside this service (a send-back added to or removed from a return leg).</summary>
    internal static void Recompute(Shipment s, Guid userId, DateTimeOffset now) => RecomputeShipment(s, userId, now);

    private static void RecomputeShipment(Shipment s, Guid userId, DateTimeOffset now)
    {
        if (s.Status is ShipmentStatus.Cancelled) return;
        foreach (var c in s.Consignments) RecomputeConsignment(s, c, userId, now);

        var live = s.Consignments.Where(c => c.Status != ConsignmentStatus.Cancelled && c.Lines.Any(l => l.Status == ConsignmentLineStatus.Active)).ToList();
        var anyLoaded = live.Any(c => c.Status == ConsignmentStatus.Loaded || c.Lines.Any(l => l.Status == ConsignmentLineStatus.Active && l.LoadedBaseQty > 0));
        var all = live.Count > 0 && live.All(c => c.Status == ConsignmentStatus.Loaded);
        // FI-D58: a return leg carrying only send-back items (already in Transit) is ready as soon as it has its van / reference.
        if (live.Count == 0 && s.SendBacks.Any(b => b.Status == SendBackStatus.Planned)) all = true;

        s.Status = all && ReferenceValid(s) ? ShipmentStatus.ReadyToDispatch : anyLoaded ? ShipmentStatus.Loading : ShipmentStatus.Draft;
    }

    // ------------------------------------------------------------------ loading the aggregate

    private IQueryable<Shipment> Graph() => db.Shipments
        .Include(s => s.Vehicles)
        .Include(s => s.Consignments).ThenInclude(c => c.Lines)
        .Include(s => s.SendBacks)
        .AsSplitQuery();

    private async Task<Shipment?> LoadGraphAsync(Guid id, CancellationToken ct)
    {
        var shipment = await Graph().SingleOrDefaultAsync(s => s.Id == id, ct);
        return shipment is null ? null : Finish(shipment);
    }

    // Header FOR UPDATE, then the tracked graph (the Branch filter hides shipments of other source branches: null = 404).
    private async Task<Shipment?> LockAndLoadAsync(Guid id, CancellationToken ct)
    {
        if (!await StockLocks.LockShipmentAsync(db, id, ct)) return null;
        var shipment = await Graph().SingleOrDefaultAsync(s => s.Id == id, ct);
        return shipment is null ? null : Finish(shipment);
    }

    private static Shipment Finish(Shipment shipment)
    {
        shipment.Vehicles.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
        shipment.Consignments.Sort((a, b) => string.CompareOrdinal(a.ConsignmentNo, b.ConsignmentNo));
        foreach (var c in shipment.Consignments) c.Lines.Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
        return shipment;
    }

    private static Consignment FindConsignment(Shipment shipment, Guid consignmentId)
    {
        var consignment = shipment.Consignments.SingleOrDefault(c => c.Id == consignmentId)
            ?? throw new DomainValidationException("consignmentId", "This consignment is not on the shipment.");
        if (consignment.Status == ConsignmentStatus.Cancelled) throw new DomainValidationException("consignmentId", "This consignment is cancelled.");
        return consignment;
    }

    private static (Consignment Consignment, ConsignmentLine Line) FindActiveLine(Shipment shipment, Guid lineId)
    {
        foreach (var c in shipment.Consignments.Where(c => c.Status != ConsignmentStatus.Cancelled))
        {
            if (c.Lines.SingleOrDefault(l => l.Id == lineId && l.Status == ConsignmentLineStatus.Active) is { } line) return (c, line);
        }
        throw new DomainValidationException("consignmentLineId", "This is not an active allocation of the shipment.");
    }

    /// <summary>Planning edits need Draft / Loading - or (FI-D58) a return leg that is ReadyToDispatch only because of its send-back items (no live consignment),
    /// so a planner can still add return requests; RecomputeShipment then takes it back to Draft until they are loaded.</summary>
    private static void EnsurePlannable(Shipment shipment)
    {
        var sendBackOnly = shipment.Status == ShipmentStatus.ReadyToDispatch
            && !shipment.Consignments.Any(c => c.Status != ConsignmentStatus.Cancelled && c.Lines.Any(l => l.Status == ConsignmentLineStatus.Active));
        if (!sendBackOnly) EnsureStatus(shipment, ShipmentStatus.Draft, ShipmentStatus.Loading);
    }

    private static void EnsureStatus(Shipment shipment, params ShipmentStatus[] allowed)
    {
        if (!allowed.Contains(shipment.Status))
        {
            throw new DomainValidationException("status", $"This shipment is {shipment.Status}; the action needs it to be {string.Join(" or ", allowed)}.");
        }
    }

    private static DomainValidationException ReplayHidden() =>
        new("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");

    private static void Touch(Shipment s, Guid userId, DateTimeOffset now)
    {
        s.UpdatedAt = now;
        s.UpdatedByUserId = userId;
    }

    private static void Touch(Consignment c, Guid userId, DateTimeOffset now)
    {
        c.UpdatedAt = now;
        c.UpdatedByUserId = userId;
    }

    // ------------------------------------------------------------------ validation helpers

    private static string? Text(string? value, string field, bool required, int max = MaxText)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (text is null && required) throw new DomainValidationException(field, field == "reason" ? "Enter a reason." : "This field is required.");
        if (text is { } t && t.Length > max) throw new DomainValidationException(field, $"Use at most {max} characters.");
        return text;
    }

    private static (string? Provider, string? Contact, string? Reference, string? Notes) NormalizeHeader(
        TransportMode mode, TransportVia via, string? provider, string? contact, string? reference, string? notes)
    {
        if (!Enum.IsDefined(mode)) throw new DomainValidationException("transportMode", "Select a transport mode.");
        if (!Enum.IsDefined(via)) throw new DomainValidationException("transportVia", "Select own fleet or an external provider.");

        var providerName = Text(provider, "providerName", false);
        var providerContact = Text(contact, "providerContact", false);
        var transportReference = Text(reference, "transportReference", false, 100);
        var note = Text(notes, "notes", false, 500);

        if (via == TransportVia.ExternalProvider && providerName is null)
        {
            throw new DomainValidationException("providerName", "Enter the transport provider's name.");
        }
        if (via == TransportVia.OwnFleet)
        {
            providerName = null;
            providerContact = null;
        }

        // Road references come from the vehicles (or an optional reference); every other mode is identified by its document number.
        if (mode != TransportMode.Road && transportReference is null)
        {
            throw new DomainValidationException("transportReference", mode switch
            {
                TransportMode.Air => "Enter the air waybill (AWB) number.",
                TransportMode.Sea => "Enter the bill of lading number.",
                TransportMode.Rail => "Enter the railway receipt number.",
                TransportMode.Courier => "Enter the courier tracking number.",
                _ => "Enter the name of the person carrying the goods.",
            });
        }
        return (providerName, providerContact, transportReference, note);
    }

    private async Task<(Dictionary<Guid, Product> Products, Dictionary<Guid, ProductUnit> Units)> LoadProductsAndUnitsAsync(
        IEnumerable<Guid> productIds, IEnumerable<Guid> productUnitIds, CancellationToken ct)
    {
        var pids = productIds.Distinct().ToList();
        var uids = productUnitIds.Distinct().ToList();
        var products = await db.Products.Include(p => p.BaseUnit).Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var units = await db.ProductUnits.Include(u => u.Unit).Where(u => uids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        return (products, units);
    }

    private static ProductUnit RequireUnit(IReadOnlyDictionary<Guid, ProductUnit> units, Guid productUnitId, Guid productId, string field, bool requireActive)
    {
        if (!units.TryGetValue(productUnitId, out var unit)) throw new DomainValidationException(field, "Select a valid unit.");
        if (unit.ProductId != productId) throw new DomainValidationException(field, "This unit does not belong to this product.");
        if (requireActive && !unit.IsActive) throw new DomainValidationException(field, $"{unit.Label ?? unit.Unit.Name} is no longer active.");
        return unit;
    }

    // Entered decimals -> exact base conversion storable at 3 dp (never rounded) -> within the base unit's own decimals.
    private static decimal ConvertEntered(ProductUnit unit, Product product, decimal enteredQty, string field)
    {
        StockQuantity.EnsureEnteredDecimals(enteredQty, unit.Unit.DecimalPlaces, unit.Label ?? unit.Unit.Name, field);
        var baseQty = enteredQty * unit.ConversionFactorToBase;
        StockQuantity.EnsureStorable(baseQty, field);
        StockQuantity.EnsureWithinBaseDecimals(enteredQty, unit.Unit.ShortCode, baseQty, product.BaseUnit, field);
        return baseQty;
    }

    // ------------------------------------------------------------------ source location and fit (same rules as the transfer service, source side)

    private async Task<(StockLocation Location, Guid? EffectiveBranchId)> ResolveSourceAsync(Guid id, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var location = await db.StockLocations.AsNoTracking().SingleOrDefaultAsync(l => l.CompanyId == companyId && l.Id == id, ct);
        if (location is null || !location.IsActive || location.LocationType == StockLocationType.Transit)
        {
            throw new DomainValidationException(SourceField, InvalidLocation);
        }

        var effectiveBranch = location.BranchId;
        if (location.LocationType == StockLocationType.Vehicle)
        {
            var vehicle = await db.Vehicles.AsNoTracking()
                .Where(v => v.CompanyId == companyId && v.StockLocationId == location.Id)
                .Select(v => new { v.AssignedBranchId, v.IsActive })
                .SingleOrDefaultAsync(ct);
            if (vehicle is null || !vehicle.IsActive) throw new DomainValidationException(SourceField, InvalidLocation);
            effectiveBranch ??= vehicle.AssignedBranchId;
        }
        return (location, effectiveBranch);
    }

    private async Task<StockLocation> LoadSourceAsync(Shipment shipment, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        return await db.StockLocations.AsNoTracking().SingleAsync(l => l.CompanyId == companyId && l.Id == shipment.SourceLocationId, ct);
    }

    private async Task EnsureLocationActiveAsync(Guid locationId, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var active = await db.StockLocations.AsNoTracking().Where(l => l.CompanyId == companyId && l.Id == locationId).Select(l => (bool?)l.IsActive).SingleOrDefaultAsync(ct);
        if (active != true) throw new DomainValidationException("stockTransferLineId", "The request's destination location is no longer active.");
    }

    // D7: the permission held company-wide opens the source (within the membership's branches); otherwise the working branch must fit the source.
    private async Task EnsureFitAsync(string permissionCode, StockLocation source, CancellationToken ct)
    {
        if (await StockLocationRules.HasCompanyLevelAsync(permissions, permissionCode, ct))
        {
            if (!await IsAccessibleAsync(source, ct)) throw new DomainValidationException(SourceField, InvalidLocation);
            return;
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        await StockLocationRules.EnsureFitsAsync(db, source, branch.Id, false, ct);
    }

    private async Task<bool> IsAccessibleAsync(StockLocation location, CancellationToken ct)
    {
        if (db.BranchContext.AllowedBranchIds is null) return true;
        var owner = location.BranchId;
        if (owner is null && location.LocationType == StockLocationType.Vehicle)
        {
            var companyId = db.CompanyContext.RequireCompanyId();
            owner = await db.Vehicles.AsNoTracking().Where(v => v.CompanyId == companyId && v.StockLocationId == location.Id)
                .Select(v => v.AssignedBranchId).SingleOrDefaultAsync(ct);
        }
        // FI-D32 amendment: a company-level source (no owning branch) needs an all-branch membership (handled above), never a narrowed one.
        return owner is { } b && db.BranchContext.CanAccess(b);
    }

    // ------------------------------------------------------------------ audit

    // Notifications: consignment-level items link to the consignment (the destination reads it through the consignment endpoints, not the source-only shipment filter).
    private Task NotifyConsignmentAsync(string type, Shipment shipment, Consignment consignment, string[] permissions, bool dedupOnce, CancellationToken ct) =>
        notifications.PublishEventAsync(NotificationHooks.Fyi(type, NotificationCategories.Stock, permissions,
            [shipment.BranchId, consignment.DestinationBranchId], shipment.BranchId, NotificationHooks.ConsignmentDoc(consignment),
            NotificationHooks.ConsignmentPayload(shipment, consignment),
            dedupKey: dedupOnce ? $"{type}:{consignment.Id}" : null, subjectType: NotificationDocumentTypes.Consignment, subjectId: consignment.Id), ct);

    private void Audit(Guid userId, string? correlationId, string action, string target, Guid targetId, string? reason, object? before, object? after) =>
        AuditLog.Append(db, userId, correlationId, action, target, targetId, reason, before, after);

    private static object Snapshot(Shipment s) => new
    {
        shipmentNo = s.ShipmentNo,
        status = s.Status.ToString(),
        sourceLocationId = s.SourceLocationId,
        transportMode = s.TransportMode.ToString(),
        transportVia = s.TransportVia.ToString(),
        providerName = s.ProviderName,
        transportReference = s.TransportReference,
        plannedDispatchDate = s.PlannedDispatchDate,
    };
}
