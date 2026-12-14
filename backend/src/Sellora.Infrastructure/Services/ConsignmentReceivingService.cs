using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Notifications;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Phase 05 (FI-D35/D36) receiving at the destination. Verification records accepted / damaged / rejected / missing per consignment line and moves
/// NO stock; posting moves the ACCEPTED quantity Transit → destination over the line's own dispatched batch rows (ConsignmentLineId set), exactly once.
/// Damaged, rejected and missing quantities stay in Transit (not written to the batch DamagedBaseQty) until Phase 06 dispositions them.
/// Lock order: idempotency advisory lock → shipment header FOR UPDATE → consignment FOR UPDATE → transfer headers FOR UPDATE (id order) → products KEY SHARE →
/// locations KEY SHARE {destination, Transit} → StockItems ensure + FOR UPDATE. The shipment is locked first (as dispatch does) because its status is derived
/// from all of its consignments. The Branch filter on shipments is bypassed on purpose: the caller is the destination, not the source branch; visibility is the
/// destination fit, and a consignment the caller may not receive is a 404.
/// </summary>
public class ConsignmentReceivingService(SelloraDbContext db, IEffectivePermissionService? permissions = null, INotificationPublisher? notifications = null) : IConsignmentReceivingService
{
    private const int MaxNotes = 500;
    private const string DestinationField = "destinationLocationId";
    private const string InvalidLocation = "Select a valid, active stock location.";

    // ------------------------------------------------------------------ verify

    public async Task<Consignment?> ArriveAsync(Guid consignmentId, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;
        if (!await FitsAsync("StockTransfers.Receive", destination, ct)) return null;
        if (consignment.ArrivedAt is not null) return consignment; // idempotent by state
        if (consignment.Status != ConsignmentStatus.InTransit)
        {
            throw new DomainValidationException("status", $"This consignment is {consignment.Status}; only a consignment in transit can be marked arrived.");
        }

        var now = DateTimeOffset.UtcNow;
        consignment.ArrivedAt = now;
        consignment.ArrivedByUserId = userId;
        consignment.UpdatedAt = now;
        consignment.UpdatedByUserId = userId;
        Audit(userId, correlationId, AuditActions.ConsignmentArrived, consignment, null, new { arrivedAt = (DateTimeOffset?)null },
            new { consignmentNo = consignment.ConsignmentNo, shipmentNo = shipment.ShipmentNo, arrivedAt = now, expectedArrivalAt = consignment.ExpectedArrivalAt });
        await NotifyReceiveNeededAsync(shipment, consignment, ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return consignment;
    }

    public async Task<Consignment?> SetCratesBackAsync(Guid consignmentId, int? cratesBack, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (cratesBack is < 0) throw new DomainValidationException("cratesBack", "Crates cannot be negative.");
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;
        if (!await FitsAsync("StockTransfers.Receive", destination, ct)) return null;
        if (consignment.DispatchedAt is null) throw new DomainValidationException("cratesBack", "Crates come back once the consignment has been dispatched.");
        if (consignment.CratesBack == cratesBack) return consignment;

        var now = DateTimeOffset.UtcNow;
        var before = new { cratesBack = consignment.CratesBack };
        consignment.CratesBack = cratesBack;
        consignment.UpdatedAt = now;
        consignment.UpdatedByUserId = userId;
        Audit(userId, correlationId, AuditActions.ConsignmentCratesChanged, consignment, null, before,
            new { consignmentNo = consignment.ConsignmentNo, shipmentNo = shipment.ShipmentNo, cratesOut = consignment.CratesOut, cratesBack });
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return consignment;
    }

    public async Task<ConsignmentReceipt?> RecordAsync(Guid consignmentId, RecordReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes is { Length: > MaxNotes }) throw new DomainValidationException("notes", $"Use at most {MaxNotes} characters.");
        if (input.Lines is null || input.Lines.Count == 0) throw new DomainValidationException("lines", "Enter the quantities received for at least one line.");
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (li.AcceptedQuantity < 0) throw new DomainValidationException($"lines[{i}].acceptedQuantity", "Quantity cannot be negative.");
            if (li.DamagedQuantity < 0) throw new DomainValidationException($"lines[{i}].damagedQuantity", "Quantity cannot be negative.");
            if (li.RejectedQuantity < 0) throw new DomainValidationException($"lines[{i}].rejectedQuantity", "Quantity cannot be negative.");
            if (li.MissingQuantity < 0) throw new DomainValidationException($"lines[{i}].missingQuantity", "Quantity cannot be negative.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ConsignmentReceipt, input.IdempotencyKey, ct) is { } existingReceiptId)
        {
            return await ReplayAsync(consignmentId, existingReceiptId, "StockTransfers.Receive", ct);
        }

        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;
        if (!await FitsAsync("StockTransfers.Receive", destination, ct)) return null;
        EnsureReceivable(consignment);

        var byLine = consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active && l.DispatchedBaseQty > 0).ToDictionary(l => l.Id);
        var (products, units) = await LoadProductsAndUnitsAsync(byLine.Values.Select(l => l.ProductId), byLine.Values.Select(l => l.ProductUnitId), ct);

        var seen = new HashSet<Guid>();
        var prepared = new List<(ConsignmentLine Line, ReceiptLineInput Input, decimal Accepted, decimal Damaged, decimal Rejected, decimal Missing)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!byLine.TryGetValue(li.ConsignmentLineId, out var line))
            {
                throw new DomainValidationException($"lines[{i}].consignmentLineId", "This is not a dispatched line of the consignment.");
            }
            if (!seen.Add(line.Id)) throw new DomainValidationException($"lines[{i}].consignmentLineId", "This line appears more than once.");

            var unit = units[line.ProductUnitId];
            var product = products[line.ProductId];
            var accepted = ConvertEntered(unit, product, li.AcceptedQuantity, $"lines[{i}].acceptedQuantity");
            var damaged = ConvertEntered(unit, product, li.DamagedQuantity, $"lines[{i}].damagedQuantity");
            var rejected = ConvertEntered(unit, product, li.RejectedQuantity, $"lines[{i}].rejectedQuantity");
            var missing = ConvertEntered(unit, product, li.MissingQuantity, $"lines[{i}].missingQuantity");
            var total = accepted + damaged + rejected + missing;
            if (total == 0) continue;

            var open = line.DispatchedBaseQty - Accounted(line);
            if (total > open)
            {
                throw new DomainValidationException($"lines[{i}].acceptedQuantity",
                    $"Only {StockQuantity.Format(open)} {product.BaseUnit.ShortCode} of {product.Name} is still to be accounted for ({StockQuantity.Format(line.DispatchedBaseQty)} dispatched).");
            }
            prepared.Add((line, li, accepted, damaged, rejected, missing));
        }
        if (prepared.Count == 0) throw new DomainValidationException("lines", "Enter an accepted, damaged, rejected or missing quantity for at least one line.");

        var existing = await db.ConsignmentReceipts.AsNoTracking().Where(r => r.ConsignmentId == consignment.Id).Select(r => new { r.Sequence, r.Status }).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;

        // FI-D39: the company policy is snapshotted here; later setting changes never alter this receipt.
        var policy = await db.BusinessSettings.AsNoTracking().Where(s => s.CompanyId == consignment.CompanyId)
            .Select(s => new { s.ReceiptPostingMode, s.ReceiptSeparationOfDuties }).SingleOrDefaultAsync(ct);
        var mode = policy?.ReceiptPostingMode ?? ReceiptPostingMode.Direct;
        var initial = mode == ReceiptPostingMode.Direct ? ConsignmentReceiptStatus.Verified : ConsignmentReceiptStatus.PendingApproval;
        var receipt = new ConsignmentReceipt
        {
            CompanyId = consignment.CompanyId,
            Id = Guid.NewGuid(),
            ConsignmentId = consignment.Id,
            Sequence = existing.Count == 0 ? 1 : existing.Max(r => r.Sequence) + 1,
            Status = initial,
            PolicyMode = mode,
            RequireSeparation = policy?.ReceiptSeparationOfDuties ?? false,
            VerifiedAt = now,
            VerifiedByUserId = userId,
            Notes = notes,
        };

        foreach (var (line, li, accepted, damaged, rejected, missing) in prepared)
        {
            receipt.Lines.Add(new ConsignmentReceiptLine
            {
                CompanyId = consignment.CompanyId,
                ReceiptId = receipt.Id,
                ConsignmentLineId = line.Id,
                ProductId = line.ProductId,
                ProductUnitId = line.ProductUnitId,
                UnitId = line.UnitId,
                UnitCode = line.UnitCode,
                ConversionFactorToBase = line.ConversionFactorToBase,
                AcceptedEnteredQty = li.AcceptedQuantity,
                AcceptedBaseQty = accepted,
                DamagedEnteredQty = li.DamagedQuantity,
                DamagedBaseQty = damaged,
                RejectedEnteredQty = li.RejectedQuantity,
                RejectedBaseQty = rejected,
                MissingEnteredQty = li.MissingQuantity,
                MissingBaseQty = missing,
            });
            line.AcceptedBaseQty += accepted;
            line.DamagedBaseQty += damaged;
            line.RejectedBaseQty += rejected;
            line.MissingBaseQty += missing;
            line.UpdatedAt = now;
        }
        db.ConsignmentReceipts.Add(receipt);
        // FI-D53: counting goods proves the vehicle arrived; stamp it when nobody marked it first.
        if (consignment.ArrivedAt is null)
        {
            consignment.ArrivedAt = now;
            consignment.ArrivedByUserId = userId;
            consignment.UpdatedAt = now;
            consignment.UpdatedByUserId = userId;
            Audit(userId, correlationId, AuditActions.ConsignmentArrived, consignment, null, new { arrivedAt = (DateTimeOffset?)null },
                new { consignmentNo = consignment.ConsignmentNo, shipmentNo = shipment.ShipmentNo, arrivedAt = now, expectedArrivalAt = consignment.ExpectedArrivalAt, stampedBy = "receipt" });
        }

        var before = new { consignmentStatus = consignment.Status.ToString(), shipmentStatus = shipment.Status.ToString() };
        TransitStatus.Recompute(shipment, consignment, [.. existing.Select(r => r.Status), initial], userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentReceiptVerified, consignment, notes, before, Snapshot(shipment, consignment, receipt));
        await notifications.CloseAsync(consignment.Id, ct, NotificationActionTypes.ConsignmentReceive);
        if (receipt.Status == ConsignmentReceiptStatus.PendingApproval)
        {
            // FI-D39/FI-D35: separation of duties - the person who recorded the receipt never gets the approval item.
            await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.ReceiptRecorded, NotificationCategories.Stock, NotificationActionTypes.ReceiptApprove,
                ["StockTransfers.ApproveReceipt"], [consignment.DestinationBranchId], consignment.DestinationBranchId, NotificationHooks.ConsignmentDoc(consignment),
                "ConsignmentReceipt", receipt.Id, NotificationHooks.ConsignmentPayload(shipment, consignment, new { receiptId = receipt.Id, receipt.Sequence }),
                receipt.RequireSeparation ? [receipt.VerifiedByUserId] : []), ct);
        }

        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.ConsignmentReceipt, receipt.Id, _ => receipt.Notes);
        Idempotency.Record(db, userId, Idempotency.ConsignmentReceipt, input.IdempotencyKey, receipt.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return receipt;
    }

    // ------------------------------------------------------------------ post / approve

    /// <summary>Direct-mode post: a Receive holder at the destination posts a Verified receipt. SupervisorApproval receipts are refused (use approve).</summary>
    public Task<ConsignmentReceipt?> PostAsync(Guid consignmentId, Guid receiptId, PostReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        PostCoreAsync(consignmentId, receiptId, input.IdempotencyKey, Idempotency.ConsignmentReceiptPost, "StockTransfers.Receive", approve: false, userId, correlationId, ct);

    /// <summary>Supervisor-mode approval: an ApproveReceipt holder at the destination posts a PendingApproval receipt; identical stock effect to a direct post.</summary>
    public Task<ConsignmentReceipt?> ApproveAsync(Guid consignmentId, Guid receiptId, ApproveReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        PostCoreAsync(consignmentId, receiptId, input.IdempotencyKey, Idempotency.ConsignmentReceiptApprove, "StockTransfers.ApproveReceipt", approve: true, userId, correlationId, ct);

    private async Task<ConsignmentReceipt?> PostCoreAsync(
        Guid consignmentId, Guid receiptId, string? idempotencyKey, string idempotencyScope, string permissionCode, bool approve, Guid userId, string? correlationId, CancellationToken ct)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, idempotencyScope, idempotencyKey, ct) is { } existingReceiptId)
        {
            if (existingReceiptId != receiptId) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different receipt.");
            return await ReplayAsync(consignmentId, receiptId, permissionCode, ct);
        }

        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;
        if (!await FitsAsync(permissionCode, destination, ct)) return null;

        var receipt = await db.ConsignmentReceipts.Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == receiptId && r.ConsignmentId == consignmentId, ct);
        if (receipt is null) return null;
        if (receipt.Status == ConsignmentReceiptStatus.Posted) return receipt; // exactly once: a second post is a no-op (idempotent by state)
        if (receipt.Status == ConsignmentReceiptStatus.RejectedForCorrection)
        {
            throw new DomainValidationException("status", "This receipt was rejected for correction; record a corrected receipt instead.");
        }
        if (approve && receipt.PolicyMode != ReceiptPostingMode.SupervisorApproval)
        {
            throw new DomainValidationException("status", "This receipt does not need approval; post it directly.");
        }
        if (!approve && receipt.PolicyMode == ReceiptPostingMode.SupervisorApproval)
        {
            throw new DomainValidationException("status", "This receipt needs supervisor approval; it cannot be posted directly.");
        }
        if (receipt.RequireSeparation && receipt.VerifiedByUserId == userId)
        {
            throw new DomainValidationException("receiptId", approve
                ? "Separation of duties: the person who recorded this receipt cannot approve it."
                : "Separation of duties: the person who recorded this receipt cannot post it.");
        }
        EnsureReceivable(consignment);

        var companyId = db.CompanyContext.RequireCompanyId();
        var transit = await db.StockLocations.AsNoTracking().SingleOrDefaultAsync(l => l.CompanyId == companyId && l.LocationType == StockLocationType.Transit, ct)
            ?? throw new InvalidOperationException("The company has no Transit location.");

        var accepting = receipt.Lines.Where(l => l.AcceptedBaseQty > 0).OrderBy(l => l.ProductId).ThenBy(l => l.ConsignmentLineId).ToList();
        var lineById = consignment.Lines.ToDictionary(l => l.Id);
        var now = DateTimeOffset.UtcNow;

        if (accepting.Count > 0)
        {
            var transferIds = accepting.Select(l => lineById[l.ConsignmentLineId].StockTransferId).Distinct().Order().ToList();
            foreach (var tid in transferIds) await StockLocks.LockTransferAsync(db, tid, ct);
            var transfers = await db.StockTransfers.IgnoreQueryFilters([BranchQueryFilter.Name]).Include(t => t.Lines)
                .Where(t => transferIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);

            var productIds = accepting.Select(l => l.ProductId).Distinct().ToList();
            await StockLocks.LockProductsKeyShareAsync(db, productIds, ct);
            await StockLocks.LockLocationsKeyShareAsync(db, [destination.Id, transit.Id], ct);
            var active = await db.StockLocations.AsNoTracking().Where(l => l.CompanyId == companyId && l.Id == destination.Id).Select(l => (bool?)l.IsActive).SingleOrDefaultAsync(ct);
            if (active != true) throw new DomainValidationException(DestinationField, InvalidLocation);
            var items = await StockLocks.EnsureAndLockStockItemsAsync(db, productIds.SelectMany(p => new[] { (destination.Id, p), (transit.Id, p) }), ct);

            var consignmentLineIds = accepting.Select(l => l.ConsignmentLineId).ToList();
            var rows = await db.StockTransferLineBatches.Where(b => b.ConsignmentLineId != null && consignmentLineIds.Contains(b.ConsignmentLineId.Value)).ToListAsync(ct);
            var batchIds = rows.Select(r => r.PurchaseBatchId).Distinct().ToList();
            var batches = await db.PurchaseBatches.Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);

            foreach (var rl in accepting)
            {
                var line = lineById[rl.ConsignmentLineId];
                var transfer = transfers[line.StockTransferId];
                var requestLine = transfer.Lines.Single(l => l.Id == line.StockTransferLineId);
                var transitItem = items[(transit.Id, rl.ProductId)];
                var destinationItem = items[(destination.Id, rl.ProductId)];

                // Only this consignment line's own batch rows, oldest batch first - never the shared Transit balance.
                var draws = Take(rows.Where(r => r.ConsignmentLineId == line.Id), batches, rl.AcceptedBaseQty, line.Id);
                foreach (var (row, batch, take) in draws)
                {
                    await StockPosting.MoveBatchAsync(db, transitItem, destinationItem, batch, take, ct);
                    row.ReceivedBaseQty += take;
                    var entered = draws.Count == 1 ? rl.AcceptedEnteredQty : (decimal?)null;
                    db.StockMovements.Add(Ledger(userId, consignment, receipt, transfer, requestLine, rl, StockMovementType.TransferOut, transit.Id, batch.Id, -take, entered));
                    db.StockMovements.Add(Ledger(userId, consignment, receipt, transfer, requestLine, rl, StockMovementType.TransferIn, destination.Id, batch.Id, take, entered));
                }
                line.PostedBaseQty += rl.AcceptedBaseQty;
                line.UpdatedAt = now;
                requestLine.ReceivedBaseQty += rl.AcceptedBaseQty;
            }
        }

        receipt.Status = ConsignmentReceiptStatus.Posted;
        receipt.PostedAt = now;
        receipt.PostedByUserId = userId;

        var statuses = await db.ConsignmentReceipts.AsNoTracking().Where(r => r.ConsignmentId == consignment.Id && r.Id != receipt.Id).Select(r => r.Status).ToListAsync(ct);
        var before = new { consignmentStatus = consignment.Status.ToString(), shipmentStatus = shipment.Status.ToString() };
        TransitStatus.Recompute(shipment, consignment, [.. statuses, ConsignmentReceiptStatus.Posted], userId, now);
        Audit(userId, correlationId, approve ? AuditActions.ConsignmentReceiptApproved : AuditActions.ConsignmentReceiptPosted, consignment, null, before, Snapshot(shipment, consignment, receipt));
        if (notifications is not null)
        {
            await notifications.CloseAsync(receipt.Id, ct, NotificationActionTypes.ReceiptApprove);
            var receiptInfo = new { receiptId = receipt.Id, receipt.Sequence };
            if (approve) await NotifyConsignmentFyiAsync(NotificationTypes.ReceiptApproved, shipment, consignment, ["StockTransfers.View"], false, receiptInfo, ct);
            var shortBy = receipt.Lines.Any(l => l.DamagedBaseQty > 0 || l.RejectedBaseQty > 0 || l.MissingBaseQty > 0);
            if (!shortBy && consignment.Status == ConsignmentStatus.Received)
            {
                await NotifyConsignmentFyiAsync(NotificationTypes.TransferReceived, shipment, consignment, ["StockTransfers.View"], false, receiptInfo, ct);
            }
            else
            {
                await NotifyConsignmentFyiAsync(NotificationTypes.TransferPartiallyReceived, shipment, consignment, ["StockTransfers.View"], true, receiptInfo, ct);
            }
            if (shortBy)
            {
                // Company-level decision (StockTransfers.Resolve is company-only): reaches company-wide holders only.
                await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.TransferShortage, NotificationCategories.Stock, NotificationActionTypes.ShortageResolve,
                    ["StockTransfers.Resolve"], [shipment.BranchId, consignment.DestinationBranchId], consignment.DestinationBranchId, NotificationHooks.ConsignmentDoc(consignment),
                    NotificationDocumentTypes.Consignment, consignment.Id, NotificationHooks.ConsignmentPayload(shipment, consignment, receiptInfo), warning: true), ct);
            }
        }

        Idempotency.Record(db, userId, idempotencyScope, idempotencyKey, receipt.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return receipt;
    }

    // ------------------------------------------------------------------ reject

    // FI-D39: Direct receipts are rejected by a Receive holder, SupervisorApproval receipts by an ApproveReceipt holder.
    private static string RejectPermission(ConsignmentReceipt r) => r.PolicyMode == ReceiptPostingMode.SupervisorApproval ? "StockTransfers.ApproveReceipt" : "StockTransfers.Receive";

    public async Task<ConsignmentReceipt?> RejectAsync(Guid consignmentId, Guid receiptId, RejectReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        var reason = AuditLog.RequireReason(input.Reason);
        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ConsignmentReceiptReject, input.IdempotencyKey, ct) is { } existingReceiptId)
        {
            if (existingReceiptId != receiptId) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different receipt.");
            return await ReplayAsync(consignmentId, receiptId, null, ct);
        }

        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;

        var receipt = await db.ConsignmentReceipts.Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == receiptId && r.ConsignmentId == consignmentId, ct);
        if (receipt is null) return null;
        if (!await FitsAsync(RejectPermission(receipt), destination, ct)) return null;

        if (receipt.Status == ConsignmentReceiptStatus.RejectedForCorrection) return receipt; // idempotent by state
        if (receipt.Status == ConsignmentReceiptStatus.Posted)
        {
            throw new DomainValidationException("status", "A posted receipt is immutable and cannot be rejected.");
        }
        EnsureReceivable(consignment);

        // Under the consignment lock: the receipt's quantities stop counting as accounted so a corrected receipt can be recorded.
        var now = DateTimeOffset.UtcNow;
        var lineById = consignment.Lines.ToDictionary(l => l.Id);
        foreach (var rl in receipt.Lines)
        {
            var line = lineById[rl.ConsignmentLineId];
            line.AcceptedBaseQty -= rl.AcceptedBaseQty;
            line.DamagedBaseQty -= rl.DamagedBaseQty;
            line.RejectedBaseQty -= rl.RejectedBaseQty;
            line.MissingBaseQty -= rl.MissingBaseQty;
            line.UpdatedAt = now;
        }
        receipt.Status = ConsignmentReceiptStatus.RejectedForCorrection;
        receipt.RejectedAt = now;
        receipt.RejectedByUserId = userId;
        receipt.RejectionReason = reason;

        var statuses = await db.ConsignmentReceipts.AsNoTracking().Where(r => r.ConsignmentId == consignment.Id && r.Id != receipt.Id).Select(r => r.Status).ToListAsync(ct);
        var before = new { consignmentStatus = consignment.Status.ToString(), shipmentStatus = shipment.Status.ToString() };
        TransitStatus.Recompute(shipment, consignment, [.. statuses, ConsignmentReceiptStatus.RejectedForCorrection], userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentReceiptRejected, consignment, reason, before, Snapshot(shipment, consignment, receipt));
        if (notifications is not null)
        {
            await notifications.CloseAsync(receipt.Id, ct, NotificationActionTypes.ReceiptApprove);
            await NotifyConsignmentFyiAsync(NotificationTypes.ReceiptRejected, shipment, consignment, ["StockTransfers.View"], true, new { receiptId = receipt.Id, receipt.Sequence, reason }, ct);
            await NotifyReceiveNeededAsync(shipment, consignment, ct); // the rejected receipt must be recorded again
        }

        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.Consignment, consignment.Id, _ => reason);
        Idempotency.Record(db, userId, Idempotency.ConsignmentReceiptReject, input.IdempotencyKey, receipt.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return receipt;
    }

    // ------------------------------------------------------------------ dispositions (FI-D40)

    public async Task<ConsignmentDisposition?> DispositionAsync(Guid consignmentId, RecordDispositionInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        var reason = AuditLog.RequireReason(input.Reason);
        if (input.Lines is null || input.Lines.Count == 0) throw new DomainValidationException("lines", "Enter at least one disposition line.");
        var duplicates = new HashSet<(Guid, DispositionBucket, DispositionAction)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!Enum.IsDefined(li.Bucket)) throw new DomainValidationException($"lines[{i}].bucket", "Choose damaged, rejected or missing.");
            if (!Enum.IsDefined(li.Action)) throw new DomainValidationException($"lines[{i}].action", "Choose write-off, return to source or accept to destination.");
            if (li.Quantity <= 0) throw new DomainValidationException($"lines[{i}].quantity", "Enter a quantity above zero.");
            if (!duplicates.Add((li.ConsignmentLineId, li.Bucket, li.Action)))
            {
                throw new DomainValidationException($"lines[{i}].consignmentLineId", "This line, bucket and action appear more than once.");
            }
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.ConsignmentDisposition, input.IdempotencyKey, ct) is { } existingId)
        {
            return await ReplayDispositionAsync(consignmentId, existingId, ct);
        }

        // A company-level decision (like the legacy resolve): a caller without company-wide Resolve gets the same null (404) as for an unknown id, so the
        // answer never reveals whether the consignment exists (the receive / post / approve stance). Checked before any lock.
        if (!await StockLocationRules.HasCompanyLevelAsync(permissions, "StockTransfers.Resolve", ct)) return null;

        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;

        // The resolver's branch allocation must still cover both endpoints (400 otherwise).
        await EnsureResolverAsync(shipment, destination, ct);
        if (consignment.Status is not (ConsignmentStatus.InTransit or ConsignmentStatus.PartiallyReceived or ConsignmentStatus.Received))
        {
            throw new DomainValidationException("status", $"This consignment is {consignment.Status}; only a dispatched consignment with open discrepancies can be dispositioned.");
        }

        var byLine = consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active && l.DispatchedBaseQty > 0).ToDictionary(l => l.Id);
        var (products, units) = await LoadProductsAndUnitsAsync(byLine.Values.Select(l => l.ProductId), byLine.Values.Select(l => l.ProductUnitId), ct);

        var prepared = new List<(int Index, ConsignmentLine Line, DispositionLineInput Input, decimal BaseQty)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!byLine.TryGetValue(li.ConsignmentLineId, out var line))
            {
                throw new DomainValidationException($"lines[{i}].consignmentLineId", "This is not a dispatched line of the consignment.");
            }
            prepared.Add((i, line, li, ConvertEntered(units[line.ProductUnitId], products[line.ProductId], li.Quantity, $"lines[{i}].quantity")));
        }

        // Only quantity of POSTED receipts is dispositionable (FI-D40); the line counters also hold unposted receipts.
        var postedRows = await (from rl in db.ConsignmentReceiptLines.AsNoTracking()
                                join r in db.ConsignmentReceipts.AsNoTracking() on rl.ReceiptId equals r.Id
                                where r.ConsignmentId == consignment.Id && r.Status == ConsignmentReceiptStatus.Posted
                                select new { rl.ConsignmentLineId, rl.DamagedBaseQty, rl.RejectedBaseQty, rl.MissingBaseQty }).ToListAsync(ct);
        decimal PostedIn(Guid lineId, DispositionBucket b) => postedRows.Where(r => r.ConsignmentLineId == lineId)
            .Sum(r => b == DispositionBucket.Damaged ? r.DamagedBaseQty : b == DispositionBucket.Rejected ? r.RejectedBaseQty : r.MissingBaseQty);

        foreach (var group in prepared.GroupBy(p => (p.Line.Id, p.Input.Bucket)))
        {
            var line = group.First().Line;
            // FI-D58: quantity earmarked by a live send-back is not open to another disposition.
            var available = PostedIn(line.Id, group.Key.Bucket) - Dispositioned(line, group.Key.Bucket) - SendBackRules.Pending(line, group.Key.Bucket);
            if (group.Sum(g => g.BaseQty) > available)
            {
                var product = products[line.ProductId];
                throw new DomainValidationException($"lines[{group.First().Index}].quantity",
                    $"Only {StockQuantity.Format(Math.Max(available, 0))} {product.BaseUnit.ShortCode} of {product.Name} {group.Key.Bucket.ToString().ToLowerInvariant()} is posted and still open to disposition.");
            }
        }

        var disposition = await ApplyDispositionAsync(shipment, consignment, destination, prepared, reason, userId, correlationId, ct);
        // NT-OPEN: the shortage action closes on any recorded disposition (spec), even when a partial disposition leaves part of the discrepancy open.
        await notifications.CloseAsync(consignment.Id, ct, NotificationActionTypes.ShortageResolve);
        if (disposition.Lines.Any(l => l.Action == DispositionAction.WriteOff))
        {
            await NotifyConsignmentFyiAsync(NotificationTypes.TransferShortageWrittenOff, shipment, consignment, ["StockTransfers.View"], true, new { dispositionId = disposition.Id, reason }, ct);
        }

        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.Consignment, consignment.Id, _ => reason);
        Idempotency.Record(db, userId, Idempotency.ConsignmentDisposition, input.IdempotencyKey, disposition.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return disposition;
    }

    /// <summary>
    /// FI-D40 stock and counter effects of a disposition (shared by Resolve and, FI-D58, by the warehouse count of a send-back): locks transit / target items,
    /// moves the consignment line's own batches, writes the ledger, bumps the line's Dispositioned* and the request line's counters, recomputes statuses
    /// and audits. The caller has validated availability and holds the shipment / consignment locks; it records idempotency and saves.
    /// </summary>
    private async Task<ConsignmentDisposition> ApplyDispositionAsync(
        Shipment shipment, Consignment consignment, StockLocation destination, List<(int Index, ConsignmentLine Line, DispositionLineInput Input, decimal BaseQty)> prepared,
        string reason, Guid userId, string? correlationId, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var transit = await db.StockLocations.AsNoTracking().SingleOrDefaultAsync(l => l.CompanyId == companyId && l.LocationType == StockLocationType.Transit, ct)
            ?? throw new InvalidOperationException("The company has no Transit location.");
        var returning = prepared.Any(p => p.Input.Action == DispositionAction.ReturnToSource);
        var accepting = prepared.Any(p => p.Input.Action == DispositionAction.AcceptToDestination);

        var transferIds = prepared.Select(p => p.Line.StockTransferId).Distinct().Order().ToList();
        foreach (var tid in transferIds) await StockLocks.LockTransferAsync(db, tid, ct);
        var transfers = await db.StockTransfers.IgnoreQueryFilters([BranchQueryFilter.Name]).Include(t => t.Lines)
            .Where(t => transferIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);

        var productIds = prepared.Select(p => p.Line.ProductId).Distinct().ToList();
        await StockLocks.LockProductsKeyShareAsync(db, productIds, ct);
        var lockLocations = new List<Guid> { transit.Id };
        if (returning) lockLocations.Add(shipment.SourceLocationId);
        if (accepting) lockLocations.Add(destination.Id);
        await StockLocks.LockLocationsKeyShareAsync(db, lockLocations, ct);
        foreach (var (needed, locationId) in new[] { (returning, shipment.SourceLocationId), (accepting, destination.Id) })
        {
            if (!needed) continue;
            var active = await db.StockLocations.AsNoTracking().Where(l => l.CompanyId == companyId && l.Id == locationId).Select(l => (bool?)l.IsActive).SingleOrDefaultAsync(ct);
            if (active != true) throw new DomainValidationException(DestinationField, InvalidLocation);
        }

        var keys = new List<(Guid, Guid)>();
        foreach (var p in prepared)
        {
            keys.Add((transit.Id, p.Line.ProductId));
            if (p.Input.Action == DispositionAction.ReturnToSource) keys.Add((shipment.SourceLocationId, p.Line.ProductId));
            if (p.Input.Action == DispositionAction.AcceptToDestination) keys.Add((destination.Id, p.Line.ProductId));
        }
        var items = await StockLocks.EnsureAndLockStockItemsAsync(db, keys, ct);

        var lineIds = prepared.Select(p => p.Line.Id).Distinct().ToList();
        var rows = await db.StockTransferLineBatches.Where(b => b.ConsignmentLineId != null && lineIds.Contains(b.ConsignmentLineId.Value)).ToListAsync(ct);
        var batchIds = rows.Select(r => r.PurchaseBatchId).Distinct().ToList();
        var batches = await db.PurchaseBatches.Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);

        var now = DateTimeOffset.UtcNow;
        var sequence = (await db.ConsignmentDispositions.AsNoTracking().Where(d => d.ConsignmentId == consignment.Id).Select(d => (int?)d.Sequence).MaxAsync(ct) ?? 0) + 1;
        var disposition = new ConsignmentDisposition
        {
            CompanyId = consignment.CompanyId,
            Id = Guid.NewGuid(),
            ConsignmentId = consignment.Id,
            Sequence = sequence,
            Reason = reason,
            At = now,
            ByUserId = userId,
        };

        foreach (var (_, line, li, baseQty) in prepared)
        {
            var transfer = transfers[line.StockTransferId];
            var requestLine = transfer.Lines.Single(l => l.Id == line.StockTransferLineId);
            var transitItem = items[(transit.Id, line.ProductId)];

            // The consignment line's own batch rows, oldest batch first; counters are bumped per draw so later lines of this request see them.
            var draws = Take(rows.Where(r => r.ConsignmentLineId == line.Id), batches, baseQty, line.Id);
            foreach (var (row, batch, take) in draws)
            {
                var entered = draws.Count == 1 ? li.Quantity : (decimal?)null;
                switch (li.Action)
                {
                    case DispositionAction.WriteOff:
                        await StockPosting.IssueFromBatchAsync(db, transitItem, batch, take, ct);
                        row.WrittenOffBaseQty += take;
                        db.StockMovements.Add(DispositionLedger(userId, consignment, disposition, transfer, requestLine, line, StockMovementType.Adjustment, transit.Id, batch.Id, -take, entered, AdjustmentType.Loss));
                        break;
                    case DispositionAction.ReturnToSource:
                        await StockPosting.MoveBatchAsync(db, transitItem, items[(shipment.SourceLocationId, line.ProductId)], batch, take, ct);
                        row.ReturnedBaseQty += take;
                        db.StockMovements.Add(DispositionLedger(userId, consignment, disposition, transfer, requestLine, line, StockMovementType.TransferOut, transit.Id, batch.Id, -take, entered, null));
                        db.StockMovements.Add(DispositionLedger(userId, consignment, disposition, transfer, requestLine, line, StockMovementType.TransferIn, shipment.SourceLocationId, batch.Id, take, entered, null));
                        break;
                    default:
                        await StockPosting.MoveBatchAsync(db, transitItem, items[(destination.Id, line.ProductId)], batch, take, ct);
                        row.AcceptedCorrectionBaseQty += take;
                        db.StockMovements.Add(DispositionLedger(userId, consignment, disposition, transfer, requestLine, line, StockMovementType.TransferOut, transit.Id, batch.Id, -take, entered, null));
                        db.StockMovements.Add(DispositionLedger(userId, consignment, disposition, transfer, requestLine, line, StockMovementType.TransferIn, destination.Id, batch.Id, take, entered, null));
                        break;
                }
            }

            switch (li.Bucket)
            {
                case DispositionBucket.Damaged: line.DispositionedDamagedBaseQty += baseQty; break;
                case DispositionBucket.Rejected: line.DispositionedRejectedBaseQty += baseQty; break;
                default: line.DispositionedMissingBaseQty += baseQty; break;
            }
            // The request line keeps its own written-off / returned / accepted-correction counters in step with the batch rows (stock-transfers-validation, outstanding).
            if (li.Action == DispositionAction.WriteOff) requestLine.WrittenOffBaseQty += baseQty;
            else if (li.Action == DispositionAction.ReturnToSource) requestLine.ReturnedBaseQty += baseQty;
            else requestLine.AcceptedCorrectionBaseQty += baseQty;
            line.UpdatedAt = now;

            disposition.Lines.Add(new ConsignmentDispositionLine
            {
                CompanyId = consignment.CompanyId,
                DispositionId = disposition.Id,
                ConsignmentLineId = line.Id,
                ProductId = line.ProductId,
                ProductUnitId = line.ProductUnitId,
                UnitId = line.UnitId,
                UnitCode = line.UnitCode,
                ConversionFactorToBase = line.ConversionFactorToBase,
                Bucket = li.Bucket,
                Action = li.Action,
                EnteredQty = li.Quantity,
                BaseQty = baseQty,
            });
        }
        db.ConsignmentDispositions.Add(disposition);

        var statuses = await db.ConsignmentReceipts.AsNoTracking().Where(r => r.ConsignmentId == consignment.Id).Select(r => r.Status).ToListAsync(ct);
        var before = new { consignmentStatus = consignment.Status.ToString(), shipmentStatus = shipment.Status.ToString() };
        TransitStatus.Recompute(shipment, consignment, statuses, userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentDispositioned, consignment, reason, before, new
        {
            shipmentNo = shipment.ShipmentNo,
            shipmentStatus = shipment.Status.ToString(),
            consignmentNo = consignment.ConsignmentNo,
            consignmentStatus = consignment.Status.ToString(),
            dispositionId = disposition.Id,
            sequence = disposition.Sequence,
            lines = disposition.Lines.Select(l => new { l.ConsignmentLineId, l.ProductId, bucket = l.Bucket.ToString(), action = l.Action.ToString(), baseQty = l.BaseQty }).ToList(),
        });
        return disposition;
    }

    private async Task EnsureResolverAsync(Shipment shipment, StockLocation destination, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var source = await db.StockLocations.AsNoTracking().SingleAsync(l => l.CompanyId == companyId && l.Id == shipment.SourceLocationId, ct);
        if (!await BranchAllowsAsync(source, ct) || !await BranchAllowsAsync(destination, ct)) throw new DomainValidationException(DestinationField, InvalidLocation);
    }

    private async Task<ConsignmentDisposition?> ReplayDispositionAsync(Guid consignmentId, Guid dispositionId, CancellationToken ct)
    {
        var disposition = await db.ConsignmentDispositions.AsNoTracking().Include(d => d.Lines).SingleOrDefaultAsync(d => d.Id == dispositionId, ct);
        if (disposition is null || disposition.ConsignmentId != consignmentId)
        {
            throw new DomainValidationException("IdempotencyKey", "This key was already used for a different consignment.");
        }
        if (!await StockLocationRules.HasCompanyLevelAsync(permissions, "StockTransfers.Resolve", ct))
        {
            throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current access.");
        }
        return disposition;
    }

    // ------------------------------------------------------------------ FI-D58 send back on the van

    public async Task<ConsignmentSendBack?> CreateSendBackAsync(Guid consignmentId, CreateSendBackInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes is { Length: > MaxNotes }) throw new DomainValidationException("notes", $"Use at most {MaxNotes} characters.");
        if (input.Lines is null || input.Lines.Count == 0) throw new DomainValidationException("lines", "Enter what goes back on the van.");
        var seen = new HashSet<(Guid, DispositionBucket)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (li.Bucket is not (DispositionBucket.Damaged or DispositionBucket.Rejected)) throw new DomainValidationException($"lines[{i}].bucket", "Only damaged or rejected goods go back on the van.");
            if (li.Quantity <= 0) throw new DomainValidationException($"lines[{i}].quantity", "Enter a quantity above zero.");
            if (!seen.Add((li.ConsignmentLineId, li.Bucket))) throw new DomainValidationException($"lines[{i}].consignmentLineId", "This line and bucket appear more than once.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        if (await Idempotency.FindAsync(db, userId, Idempotency.ConsignmentSendBack, input.IdempotencyKey, ct) is { } existingId)
        {
            var replay = await db.ConsignmentSendBacks.AsNoTracking().Include(b => b.Lines).SingleOrDefaultAsync(b => b.Id == existingId, ct);
            if (replay is null || replay.ConsignmentId != consignmentId) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different consignment.");
            return replay;
        }

        var loaded = await LockAndLoadAsync(consignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;
        if (!await FitsAsync("StockTransfers.Receive", destination, ct)) return null;
        if (consignment.ShipmentVehicleId is null) throw new DomainValidationException("consignmentId", "This consignment has no vehicle to send goods back on.");
        if (consignment.Status is not (ConsignmentStatus.InTransit or ConsignmentStatus.PartiallyReceived or ConsignmentStatus.Received))
        {
            throw new DomainValidationException("status", $"This consignment is {consignment.Status}; only a received consignment with open damaged / rejected goods can send them back.");
        }

        var byLine = consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active && l.DispatchedBaseQty > 0).ToDictionary(l => l.Id);
        var (products, units) = await LoadProductsAndUnitsAsync(byLine.Values.Select(l => l.ProductId), byLine.Values.Select(l => l.ProductUnitId), ct);
        // Posted receipts only (owner decision: after the receipt is posted) - the same base the Resolve flow works from.
        var postedRows = await (from rl in db.ConsignmentReceiptLines.AsNoTracking()
                                join r in db.ConsignmentReceipts.AsNoTracking() on rl.ReceiptId equals r.Id
                                where r.ConsignmentId == consignment.Id && r.Status == ConsignmentReceiptStatus.Posted
                                select new { rl.ConsignmentLineId, rl.DamagedBaseQty, rl.RejectedBaseQty }).ToListAsync(ct);

        var prepared = new List<(ConsignmentLine Line, SendBackLineInput Input, decimal BaseQty)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!byLine.TryGetValue(li.ConsignmentLineId, out var line)) throw new DomainValidationException($"lines[{i}].consignmentLineId", "This is not a dispatched line of the consignment.");
            var baseQty = ConvertEntered(units[line.ProductUnitId], products[line.ProductId], li.Quantity, $"lines[{i}].quantity");
            var posted = postedRows.Where(r => r.ConsignmentLineId == line.Id).Sum(r => li.Bucket == DispositionBucket.Damaged ? r.DamagedBaseQty : r.RejectedBaseQty);
            var open = posted - Dispositioned(line, li.Bucket) - SendBackRules.Pending(line, li.Bucket);
            if (baseQty > open)
            {
                var product = products[line.ProductId];
                throw new DomainValidationException($"lines[{i}].quantity",
                    $"Only {StockQuantity.Format(Math.Max(open, 0))} {product.BaseUnit.ShortCode} of {product.Name} {li.Bucket.ToString().ToLowerInvariant()} is posted and still open.");
            }
            prepared.Add((line, li, baseQty));
        }

        // The van's return leg: the live one (must not have left), or opened now on the receiver's own fit.
        var legId = consignment.ShipmentVehicleId.Value;
        var returnId = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(x => x.ReturnOfShipmentVehicleId == legId && x.Status != ShipmentStatus.Cancelled).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (returnId is null)
        {
            var opened = await new ShipmentService(db, permissions).OpenReturnLegForSendBackAsync(consignment.Id, userId, correlationId, ct)
                ?? throw new DomainValidationException("consignmentId", "The van's return trip cannot be opened from your branch.");
            returnId = opened.Id;
        }
        if (!await StockLocks.LockShipmentAsync(db, returnId.Value, ct)) throw new DomainValidationException("consignmentId", "The van's return trip is not available.");
        var returnLeg = await db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Include(x => x.Vehicles).Include(x => x.Consignments).ThenInclude(c => c.Lines).Include(x => x.SendBacks).AsSplitQuery()
            .SingleAsync(x => x.Id == returnId.Value, ct);
        if (returnLeg.Status == ShipmentStatus.Cancelled)
        {
            throw new DomainValidationException("consignmentId", $"The van's return trip {returnLeg.ShipmentNo} was just cancelled; try again to open a new one.");
        }
        if (returnLeg.Status is not (ShipmentStatus.Draft or ShipmentStatus.Loading or ShipmentStatus.ReadyToDispatch))
        {
            throw new DomainValidationException("consignmentId", $"The van's return trip {returnLeg.ShipmentNo} has already left; send these goods back on a new trip or ask for them to be resolved.");
        }

        var now = DateTimeOffset.UtcNow;
        var sequence = (await db.ConsignmentSendBacks.AsNoTracking().Where(b => b.ConsignmentId == consignment.Id).Select(b => (int?)b.Sequence).MaxAsync(ct) ?? 0) + 1;
        var sendBack = new ConsignmentSendBack
        {
            CompanyId = consignment.CompanyId,
            Id = Guid.NewGuid(),
            ConsignmentId = consignment.Id,
            ReturnShipmentId = returnLeg.Id,
            Sequence = sequence,
            Notes = notes,
            CreatedAt = now,
            CreatedByUserId = userId,
        };
        foreach (var (line, li, baseQty) in prepared)
        {
            sendBack.Lines.Add(new ConsignmentSendBackLine
            {
                CompanyId = consignment.CompanyId, Id = Guid.NewGuid(), SendBackId = sendBack.Id, ConsignmentLineId = line.Id,
                Bucket = li.Bucket, EnteredQty = li.Quantity, BaseQty = baseQty,
            });
            if (li.Bucket == DispositionBucket.Damaged) line.SendBackPendingDamagedBaseQty += baseQty;
            else line.SendBackPendingRejectedBaseQty += baseQty;
            line.UpdatedAt = now;
        }
        db.ConsignmentSendBacks.Add(sendBack);
        if (!returnLeg.SendBacks.Contains(sendBack)) returnLeg.SendBacks.Add(sendBack);
        ShipmentService.Recompute(returnLeg, userId, now);

        Audit(userId, correlationId, AuditActions.ConsignmentSentBack, consignment, notes, new { sendBack = (Guid?)null }, new
        {
            consignmentNo = consignment.ConsignmentNo, shipmentNo = shipment.ShipmentNo, returnShipmentNo = returnLeg.ShipmentNo, sendBackId = sendBack.Id, sendBack.Sequence,
            lines = sendBack.Lines.Select(l => new { l.ConsignmentLineId, bucket = l.Bucket.ToString(), l.BaseQty }).ToList(),
        });
        if (notifications is not null)
        {
            var payload = SendBackPayload(consignment, sendBack.Id, shipment.BranchId);
            await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.SendBackCreated, NotificationCategories.Stock, ["StockTransfers.View"],
                [shipment.BranchId, consignment.DestinationBranchId], consignment.DestinationBranchId, NotificationHooks.ConsignmentDoc(consignment), payload), ct);
            await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.SendBackReceiveNeeded, NotificationCategories.Stock, NotificationActionTypes.SendBackReceive,
                ["StockTransfers.Receive"], [shipment.BranchId], shipment.BranchId, NotificationHooks.ConsignmentDoc(consignment),
                "ConsignmentSendBack", sendBack.Id, payload), ct);
        }
        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.ConsignmentSendBack, sendBack.Id, _ => sendBack.Notes);
        Idempotency.Record(db, userId, Idempotency.ConsignmentSendBack, input.IdempotencyKey, sendBack.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return sendBack;
    }

    public async Task<ConsignmentSendBack?> CancelSendBackAsync(Guid sendBackId, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var head = await db.ConsignmentSendBacks.AsNoTracking().Where(b => b.Id == sendBackId).Select(b => new { b.ConsignmentId, b.ReturnShipmentId }).SingleOrDefaultAsync(ct);
        if (head is null) return null;
        var loaded = await LockAndLoadAsync(head.ConsignmentId, ct);
        if (loaded is null) return null;
        var (_, consignment, destination) = loaded.Value;
        if (!await FitsAsync("StockTransfers.Receive", destination, ct)) return null;
        if (!await StockLocks.LockShipmentAsync(db, head.ReturnShipmentId, ct)) return null;

        var returnLeg = await db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Include(x => x.Vehicles).Include(x => x.Consignments).ThenInclude(c => c.Lines).Include(x => x.SendBacks).ThenInclude(b => b.Lines).AsSplitQuery()
            .SingleAsync(x => x.Id == head.ReturnShipmentId, ct);
        var sendBack = returnLeg.SendBacks.Single(b => b.Id == sendBackId);
        if (sendBack.Status == SendBackStatus.Cancelled) return sendBack;
        if (sendBack.Status != SendBackStatus.Planned) throw new DomainValidationException("status", $"This send-back is {sendBack.Status}; only one still waiting for the van can be cancelled.");

        var now = DateTimeOffset.UtcNow;
        await SendBackRules.ReleaseAsync(db, sendBack, userId, now, ct);
        ShipmentService.Recompute(returnLeg, userId, now);
        Audit(userId, correlationId, AuditActions.ConsignmentSendBackCancelled, consignment, null, new { status = SendBackStatus.Planned.ToString() },
            new { consignmentNo = consignment.ConsignmentNo, sendBackId, returnShipmentNo = returnLeg.ShipmentNo });
        await NotifySendBackClosedAsync(NotificationTypes.SendBackCancelled, consignment, sendBackId, ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return sendBack;
    }

    public async Task<ConsignmentSendBack?> ReceiveSendBackAsync(Guid sendBackId, ReceiveSendBackInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        if (input.Lines is null || input.Lines.Count == 0) throw new DomainValidationException("lines", "Enter what arrived for each line.");
        for (var i = 0; i < input.Lines.Count; i++)
        {
            if (input.Lines[i].ReceivedQuantity < 0) throw new DomainValidationException($"lines[{i}].receivedQuantity", "Quantity cannot be negative.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        if (await Idempotency.FindAsync(db, userId, Idempotency.ConsignmentSendBackReceive, input.IdempotencyKey, ct) is { } existingId)
        {
            if (existingId != sendBackId) throw new DomainValidationException("IdempotencyKey", "This key was already used for a different send-back.");
            return await db.ConsignmentSendBacks.AsNoTracking().Include(b => b.Lines).SingleAsync(b => b.Id == sendBackId, ct);
        }

        var head = await db.ConsignmentSendBacks.AsNoTracking().Where(b => b.Id == sendBackId).Select(b => new { b.ConsignmentId, b.ReturnShipmentId }).SingleOrDefaultAsync(ct);
        if (head is null) return null;
        var loaded = await LockAndLoadAsync(head.ConsignmentId, ct);
        if (loaded is null) return null;
        var (shipment, consignment, destination) = loaded.Value;
        // The goods come back to the shipment's source: the warehouse's Receive counts them (owner decision).
        var companyId = db.CompanyContext.RequireCompanyId();
        var source = await db.StockLocations.AsNoTracking().SingleAsync(l => l.CompanyId == companyId && l.Id == shipment.SourceLocationId, ct);
        if (!await FitsAsync("StockTransfers.Receive", source, ct)) return null;
        if (!await StockLocks.LockShipmentAsync(db, head.ReturnShipmentId, ct)) return null;

        var returnLeg = await db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Include(x => x.Consignments).Include(x => x.SendBacks).ThenInclude(b => b.Lines).AsSplitQuery()
            .SingleAsync(x => x.Id == head.ReturnShipmentId, ct);
        var sendBack = returnLeg.SendBacks.Single(b => b.Id == sendBackId);
        if (sendBack.Status != SendBackStatus.InTransit)
        {
            throw new DomainValidationException("status", sendBack.Status == SendBackStatus.Planned
                ? "This send-back has not left yet; it is counted once the van's return trip arrives."
                : $"This send-back is {sendBack.Status}.");
        }

        var byLine = consignment.Lines.ToDictionary(l => l.Id);
        var (products, units) = await LoadProductsAndUnitsAsync(byLine.Values.Select(l => l.ProductId), byLine.Values.Select(l => l.ProductUnitId), ct);
        var counted = new Dictionary<Guid, (decimal Entered, decimal Base)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            var row = sendBack.Lines.SingleOrDefault(l => l.Id == li.SendBackLineId)
                ?? throw new DomainValidationException($"lines[{i}].sendBackLineId", "This is not a line of the send-back.");
            if (counted.ContainsKey(row.Id)) throw new DomainValidationException($"lines[{i}].sendBackLineId", "This line appears more than once.");
            var line = byLine[row.ConsignmentLineId];
            var received = li.ReceivedQuantity == 0 ? 0m : ConvertEntered(units[line.ProductUnitId], products[line.ProductId], li.ReceivedQuantity, $"lines[{i}].receivedQuantity");
            if (received > row.BaseQty) throw new DomainValidationException($"lines[{i}].receivedQuantity", "More than was sent back cannot arrive.");
            counted[row.Id] = (li.ReceivedQuantity, received);
        }
        if (counted.Count != sendBack.Lines.Count) throw new DomainValidationException("lines", "Count every line of the send-back (0 when nothing arrived).");

        var now = DateTimeOffset.UtcNow;
        // Release the earmark first, then book what arrived as a Return-to-source disposition (stock Transit → source, line and request counters).
        await SendBackRules.ReleaseEarmarksAsync(db, sendBack, ct);
        foreach (var row in sendBack.Lines) row.ReceivedBaseQty = counted[row.Id].Base;
        var prepared = sendBack.Lines.Where(r => counted[r.Id].Base > 0).Select((r, i) => (i, byLine[r.ConsignmentLineId],
            new DispositionLineInput(r.ConsignmentLineId, r.Bucket, DispositionAction.ReturnToSource, counted[r.Id].Entered), counted[r.Id].Base)).ToList();
        if (prepared.Count > 0)
        {
            var disposition = await ApplyDispositionAsync(shipment, consignment, destination, prepared,
                $"Sent back on {returnLeg.ShipmentNo}, counted at the warehouse", userId, correlationId, ct);
            sendBack.DispositionId = disposition.Id;
            // Same rule as a direct Resolve (NT-OPEN): any recorded disposition closes the consignment's shortage action.
            await notifications.CloseAsync(consignment.Id, ct, NotificationActionTypes.ShortageResolve);
        }
        sendBack.Status = SendBackStatus.Received;
        sendBack.ReceivedAt = now;
        sendBack.ReceivedByUserId = userId;

        // A return trip carrying only send-backs is done once they are all counted.
        if (returnLeg.Consignments.All(c => c.Status == ConsignmentStatus.Cancelled)
            && returnLeg.SendBacks.All(b => b.Status is SendBackStatus.Received or SendBackStatus.Cancelled)
            && returnLeg.Status is ShipmentStatus.Dispatched)
        {
            returnLeg.Status = ShipmentStatus.Completed;
        }

        Audit(userId, correlationId, AuditActions.ConsignmentSendBackReceived, consignment, null, new { status = SendBackStatus.InTransit.ToString() }, new
        {
            consignmentNo = consignment.ConsignmentNo, sendBackId, returnShipmentNo = returnLeg.ShipmentNo, dispositionId = sendBack.DispositionId,
            lines = sendBack.Lines.Select(l => new { l.ConsignmentLineId, bucket = l.Bucket.ToString(), sent = l.BaseQty, received = l.ReceivedBaseQty }).ToList(),
        });
        await NotifySendBackClosedAsync(NotificationTypes.SendBackReceived, consignment, sendBack.Id, ct);
        Idempotency.Record(db, userId, Idempotency.ConsignmentSendBackReceive, input.IdempotencyKey, sendBack.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return sendBack;
    }

    private static decimal Dispositioned(ConsignmentLine l, DispositionBucket b) =>
        b == DispositionBucket.Damaged ? l.DispositionedDamagedBaseQty : b == DispositionBucket.Rejected ? l.DispositionedRejectedBaseQty : l.DispositionedMissingBaseQty;

    private static StockMovement DispositionLedger(
        Guid userId, Consignment consignment, ConsignmentDisposition disposition, StockTransfer transfer, StockTransferLine requestLine, ConsignmentLine line,
        StockMovementType type, Guid locationId, Guid batchId, decimal signedQty, decimal? entered, AdjustmentType? reason)
    {
        var movement = StockTransferService.Movement(userId, transfer, requestLine, type, locationId, batchId, signedQty, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, entered, reason);
        movement.Notes = $"{consignment.ConsignmentNo} disposition {disposition.Sequence}";
        return movement;
    }

    // ------------------------------------------------------------------ helpers

    private static decimal Accounted(ConsignmentLine l) => l.AcceptedBaseQty + l.DamagedBaseQty + l.RejectedBaseQty + l.MissingBaseQty;

    // Transit left on a shipment batch row (FI-D40): dispatched - posted accepted - written off - returned - accepted by a disposition.
    private static decimal Outstanding(StockTransferLineBatch b) =>
        b.DispatchedBaseQty - b.ReceivedBaseQty - b.DamagedBaseQty - b.WrittenOffBaseQty - b.ReturnedBaseQty - b.AcceptedCorrectionBaseQty;

    private static List<(StockTransferLineBatch Row, PurchaseBatch Batch, decimal Qty)> Take(
        IEnumerable<StockTransferLineBatch> rows, IReadOnlyDictionary<Guid, PurchaseBatch> batches, decimal baseQty, Guid consignmentLineId)
    {
        var draws = new List<(StockTransferLineBatch, PurchaseBatch, decimal)>();
        var remaining = baseQty;
        foreach (var row in rows.OrderBy(b => batches[b.PurchaseBatchId].CreatedAt).ThenBy(b => batches[b.PurchaseBatchId].BatchSequence))
        {
            if (remaining <= 0) break;
            var available = Outstanding(row);
            if (available <= 0) continue;
            var take = Math.Min(available, remaining);
            draws.Add((row, batches[row.PurchaseBatchId], take));
            remaining -= take;
        }
        if (remaining > 0)
        {
            throw new InvalidOperationException($"Consignment line {consignmentLineId} has {remaining} less in its dispatched batches than its counters claim.");
        }
        return draws;
    }

    private static void EnsureReceivable(Consignment consignment)
    {
        if (consignment.Status is not (ConsignmentStatus.InTransit or ConsignmentStatus.PartiallyReceived))
        {
            throw new DomainValidationException("status", $"This consignment is {consignment.Status}; only a consignment in transit can be received.");
        }
    }

    // Shipment header FOR UPDATE, consignment FOR UPDATE, then the tracked graph. Null = unknown / other company.
    private async Task<(Shipment Shipment, Consignment Consignment, StockLocation Destination)?> LockAndLoadAsync(Guid consignmentId, CancellationToken ct)
    {
        var shipmentId = await db.Consignments.AsNoTracking().Where(c => c.Id == consignmentId).Select(c => (Guid?)c.ShipmentId).SingleOrDefaultAsync(ct);
        if (shipmentId is null) return null;
        if (!await StockLocks.LockShipmentAsync(db, shipmentId.Value, ct)) return null;
        if (!await StockLocks.LockConsignmentAsync(db, consignmentId, ct)) return null;

        var shipment = await db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Include(s => s.Consignments).ThenInclude(c => c.Lines).AsSplitQuery()
            .SingleOrDefaultAsync(s => s.Id == shipmentId.Value, ct);
        var consignment = shipment?.Consignments.SingleOrDefault(c => c.Id == consignmentId);
        if (shipment is null || consignment is null || consignment.Status == ConsignmentStatus.Cancelled || shipment.Status == ShipmentStatus.Cancelled) return null;

        var companyId = db.CompanyContext.RequireCompanyId();
        var destination = await db.StockLocations.AsNoTracking().SingleAsync(l => l.CompanyId == companyId && l.Id == consignment.DestinationLocationId, ct);
        return (shipment, consignment, destination);
    }

    private async Task<ConsignmentReceipt?> ReplayAsync(Guid consignmentId, Guid receiptId, string? permissionCode, CancellationToken ct)
    {
        var receipt = await db.ConsignmentReceipts.AsNoTracking().Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == receiptId, ct);
        if (receipt is null || receipt.ConsignmentId != consignmentId)
        {
            throw new DomainValidationException("IdempotencyKey", "This key was already used for a different consignment.");
        }

        var companyId = db.CompanyContext.RequireCompanyId();
        var destinationId = await db.Consignments.AsNoTracking().Where(c => c.Id == consignmentId).Select(c => c.DestinationLocationId).SingleAsync(ct);
        var destination = await db.StockLocations.AsNoTracking().SingleAsync(l => l.CompanyId == companyId && l.Id == destinationId, ct);
        if (!await FitsAsync(permissionCode ?? RejectPermission(receipt), destination, ct))
        {
            throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
        }
        return receipt;
    }

    private static decimal ConvertEntered(ProductUnit unit, Product product, decimal enteredQty, string field)
    {
        StockQuantity.EnsureEnteredDecimals(enteredQty, unit.Unit.DecimalPlaces, unit.Label ?? unit.Unit.Name, field);
        var baseQty = enteredQty * unit.ConversionFactorToBase;
        StockQuantity.EnsureStorable(baseQty, field);
        StockQuantity.EnsureWithinBaseDecimals(enteredQty, unit.Unit.ShortCode, baseQty, product.BaseUnit, field);
        return baseQty;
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

    // <paramref name="code"/> (Receive / ApproveReceipt) at the destination: held company-wide it opens the branches of the membership (and company-level locations);
    // otherwise it must be held at the working branch, which must fit the destination.
    private async Task<bool> FitsAsync(string code, StockLocation destination, CancellationToken ct)
    {
        if (await StockLocationRules.HasCompanyLevelAsync(permissions, code, ct))
        {
            return await BranchAllowsAsync(destination, ct);
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        if (permissions is not null && !(await permissions.GetCurrentAsync(ct)).HasAtBranch(code, branch.Id)) return false;
        return await StockLocationRules.FitsAsync(db, destination, branch.Id, false, ct);
    }

    private async Task<bool> BranchAllowsAsync(StockLocation location, CancellationToken ct)
    {
        if (db.BranchContext.AllowedBranchIds is null) return true;
        var owner = location.BranchId;
        if (owner is null && location.LocationType == StockLocationType.Vehicle)
        {
            var companyId = db.CompanyContext.RequireCompanyId();
            owner = await db.Vehicles.AsNoTracking().Where(v => v.CompanyId == companyId && v.StockLocationId == location.Id)
                .Select(v => v.AssignedBranchId).SingleOrDefaultAsync(ct);
        }
        return owner is not { } b || db.BranchContext.CanAccess(b);
    }

    private static StockMovement Ledger(
        Guid userId, Consignment consignment, ConsignmentReceipt receipt, StockTransfer transfer, StockTransferLine requestLine, ConsignmentReceiptLine line,
        StockMovementType type, Guid locationId, Guid batchId, decimal signedQty, decimal? entered)
    {
        var movement = StockTransferService.Movement(userId, transfer, requestLine, type, locationId, batchId, signedQty, line.ProductUnitId, line.UnitCode, line.ConversionFactorToBase, entered, null);
        movement.Notes = $"{consignment.ConsignmentNo} receipt {receipt.Sequence}";
        return movement;
    }

    // ---- notifications (consignment-level items link to the consignment; S = the shipment's source branch, D = the destination branch)

    private Task NotifyConsignmentFyiAsync(string type, Shipment shipment, Consignment consignment, string[] permissions, bool warning, object? extra, CancellationToken ct) =>
        notifications.PublishEventAsync(NotificationHooks.Fyi(type, NotificationCategories.Stock, permissions, [shipment.BranchId, consignment.DestinationBranchId],
            consignment.DestinationBranchId, NotificationHooks.ConsignmentDoc(consignment), NotificationHooks.ConsignmentPayload(shipment, consignment, extra), warning: warning), ct);

    private Task NotifyReceiveNeededAsync(Shipment shipment, Consignment consignment, CancellationToken ct) =>
        notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.ConsignmentArrived, NotificationCategories.Stock, NotificationActionTypes.ConsignmentReceive,
            ["StockTransfers.Receive"], [consignment.DestinationBranchId], consignment.DestinationBranchId, NotificationHooks.ConsignmentDoc(consignment),
            NotificationDocumentTypes.Consignment, consignment.Id, NotificationHooks.ConsignmentPayload(shipment, consignment)), ct);

    private async Task<Guid?> SourceBranchAsync(Consignment consignment, CancellationToken ct) =>
        await db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(x => x.Id == consignment.ShipmentId).Select(x => x.BranchId).SingleOrDefaultAsync(ct);

    private async Task NotifySendBackClosedAsync(string type, Consignment consignment, Guid sendBackId, CancellationToken ct)
    {
        if (notifications is null) return;
        await notifications.CloseAsync(sendBackId, ct, NotificationActionTypes.SendBackReceive);
        var source = await SourceBranchAsync(consignment, ct);
        await notifications.PublishEventAsync(NotificationHooks.Fyi(type, NotificationCategories.Stock, ["StockTransfers.View"], [source, consignment.DestinationBranchId],
            consignment.DestinationBranchId, NotificationHooks.ConsignmentDoc(consignment), SendBackPayload(consignment, sendBackId, source)), ct);
    }

    private object SendBackPayload(Consignment consignment, Guid sendBackId, Guid? sourceBranchId) =>
        new { consignmentNo = consignment.ConsignmentNo, sendBackId, sourceBranchId, destinationBranchId = consignment.DestinationBranchId };

    private void Audit(Guid userId, string? correlationId, string action, Consignment consignment, string? reason, object before, object after) =>
        AuditLog.Append(db, userId, correlationId, action, AuditTargets.Consignment, consignment.Id, reason, before, after);

    private static object Snapshot(Shipment shipment, Consignment consignment, ConsignmentReceipt receipt) => new
    {
        shipmentId = shipment.Id,
        shipmentNo = shipment.ShipmentNo,
        shipmentStatus = shipment.Status.ToString(),
        consignmentNo = consignment.ConsignmentNo,
        consignmentStatus = consignment.Status.ToString(),
        receiptId = receipt.Id,
        receiptSequence = receipt.Sequence,
        receiptStatus = receipt.Status.ToString(),
        lines = receipt.Lines.Select(l => new
        {
            l.ConsignmentLineId, l.ProductId, acceptedBaseQty = l.AcceptedBaseQty, damagedBaseQty = l.DamagedBaseQty,
            rejectedBaseQty = l.RejectedBaseQty, missingBaseQty = l.MissingBaseQty,
        }).ToList(),
    };
}

/// <summary>
/// FI-D36/D41: the consignment and shipment status machines after dispatch, as pure functions of line counters, receipt statuses and consignment statuses.
/// Received = every dispatched unit accounted and all live receipts posted (discrepancies may be open); Reconciled = Received AND every damaged / rejected /
/// missing unit dispositioned (a consignment without discrepancies goes straight to Reconciled at its last post). Delivered = every flown consignment Received or
/// Reconciled; Completed = every flown consignment Reconciled. Rejected receipts do not count.
/// </summary>
internal static class TransitStatus
{
    public static decimal OpenDiscrepancy(ConsignmentLine l) =>
        l.DamagedBaseQty + l.RejectedBaseQty + l.MissingBaseQty - l.DispositionedDamagedBaseQty - l.DispositionedRejectedBaseQty - l.DispositionedMissingBaseQty;

    public static void Recompute(Shipment shipment, Consignment consignment, IReadOnlyCollection<ConsignmentReceiptStatus> receipts, Guid userId, DateTimeOffset now)
    {
        if (consignment.Status is ConsignmentStatus.InTransit or ConsignmentStatus.PartiallyReceived or ConsignmentStatus.Received or ConsignmentStatus.Reconciled)
        {
            var lines = consignment.Lines.Where(l => l.Status == ConsignmentLineStatus.Active && l.DispatchedBaseQty > 0).ToList();
            decimal Accounted(ConsignmentLine l) => l.AcceptedBaseQty + l.DamagedBaseQty + l.RejectedBaseQty + l.MissingBaseQty;
            var allAccounted = lines.Count > 0 && lines.All(l => Accounted(l) == l.DispatchedBaseQty);
            var any = lines.Any(l => Accounted(l) > 0);
            var live = receipts.Where(r => r != ConsignmentReceiptStatus.RejectedForCorrection).ToList();
            var settled = allAccounted && live.Count > 0 && live.All(r => r == ConsignmentReceiptStatus.Posted);
            var next = settled && lines.All(l => OpenDiscrepancy(l) == 0) ? ConsignmentStatus.Reconciled
                : settled ? ConsignmentStatus.Received
                : any ? ConsignmentStatus.PartiallyReceived
                : ConsignmentStatus.InTransit;
            if (next != consignment.Status)
            {
                consignment.Status = next;
            }
            consignment.UpdatedAt = now;
            consignment.UpdatedByUserId = userId;
        }

        if (shipment.Status is ShipmentStatus.Dispatched or ShipmentStatus.PartiallyDelivered or ShipmentStatus.Delivered or ShipmentStatus.Completed)
        {
            var flown = shipment.Consignments.Where(c => c.Status is ConsignmentStatus.InTransit or ConsignmentStatus.PartiallyReceived or ConsignmentStatus.Received or ConsignmentStatus.Reconciled).ToList();
            if (flown.Count > 0)
            {
                static bool Done(Consignment c) => c.Status is ConsignmentStatus.Received or ConsignmentStatus.Reconciled;
                shipment.Status = flown.All(c => c.Status == ConsignmentStatus.Reconciled) ? ShipmentStatus.Completed
                    : flown.All(Done) ? ShipmentStatus.Delivered
                    : flown.Any(Done) ? ShipmentStatus.PartiallyDelivered
                    : ShipmentStatus.Dispatched;
                shipment.UpdatedAt = now;
                shipment.UpdatedByUserId = userId;
            }
        }
    }
}
