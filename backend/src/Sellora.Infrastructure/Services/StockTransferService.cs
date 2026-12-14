using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Notifications;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Phase 9 stock transfer lifecycle (design docs/architecture/multi-company/phase-9-design.md). Entered quantities are
/// converted to base units once per document line with the unit row's stored factor and snapshotted (request, dispatch and
/// every receipt line); stock state, batches and the ledger are base units only. All stock mutation goes through
/// <see cref="StockPosting"/>; this class only builds documents, counters and ledger rows.
/// Lock order for dispatch / receipt / resolve (D6): idempotency advisory lock → transfer header FOR UPDATE → products KEY
/// SHARE → locations KEY SHARE {endpoint, Transit} → StockItems ensure + FOR UPDATE over {(endpoint, p), (Transit, p)}.
/// Create / edit: products KEY SHARE → endpoint locations KEY SHARE → TRF number; no stock locks.
/// </summary>
public class StockTransferService(SelloraDbContext db, IEffectivePermissionService? permissions = null, INotificationPublisher? notifications = null) : IStockTransferService
{
    private const int MaxText = 300;
    private const int MaxCloseReason = 500;
    private const string LocationField = "stockLocationId";
    private const string InvalidLocation = "Select a valid, active stock location.";

    private enum Fit { Source, Destination, Either }

    // ------------------------------------------------------------------ create / edit / state changes

    public async Task<StockTransfer> CreateAsync(CreateStockTransferInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var notes = Text(input.Notes, "notes", required: false);
        RequireLines(input.Lines);
        RequireDifferentEndpoints(input.SourceLocationId, input.DestinationLocationId);

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.StockTransfer, input.IdempotencyKey, ct) is { } existingId)
        {
            return await LoadGraphAsync(existingId, ct)
                ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
        }

        await StockLocks.LockProductsKeyShareAsync(db, input.Lines.Select(l => l.ProductId), ct);

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        var (source, destination, sourceBranch, destinationBranch) = await ResolveEndpointsAsync(input.SourceLocationId, input.DestinationLocationId, ct);
        await EnsureFitAsync("StockTransfers.Create", Fit.Either, source, destination, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [source.Id, destination.Id], ct);
        await ResolveEndpointsAsync(input.SourceLocationId, input.DestinationLocationId, ct);

        var transit = await GetTransitAsync(ct);
        var transferId = Guid.NewGuid();
        var lines = await BuildRequestLinesAsync(transferId, input.Lines, ct);
        var transferNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Transfer, branch, ct);

        var now = DateTimeOffset.UtcNow;
        var transfer = new StockTransfer
        {
            Id = transferId,
            TransferNo = transferNo,
            BranchId = branch.Id,
            SourceLocationId = source.Id,
            DestinationLocationId = destination.Id,
            TransitLocationId = transit.Id,
            SourceBranchId = sourceBranch,
            DestinationBranchId = destinationBranch,
            Status = StockTransferStatus.Draft,
            Notes = notes,
            CreatedAt = now,
            CreatedByUserId = userId,
            Lines = lines,
        };
        if (input.Submit) await StampSubmitAsync(transfer, userId, now, ct);
        db.StockTransfers.Add(transfer);

        Audit(userId, correlationId, AuditActions.StockTransferCreated, transfer, null, Snapshot(transfer, StockTransferStatus.Draft));
        if (input.Submit)
        {
            Audit(userId, correlationId, AuditActions.StockTransferSubmitted, transfer, StockTransferStatus.Draft, Snapshot(transfer));
            await NotifyTransitionAsync(transfer, StockTransferStatus.Draft, AuditActions.StockTransferSubmitted, null, ct);
        }

        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.StockTransfer, transfer.Id, _ => transfer.Notes);
        Idempotency.Record(db, userId, Idempotency.StockTransfer, input.IdempotencyKey, transfer.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return transfer;
    }

    public async Task<StockTransfer?> UpdateDraftAsync(Guid id, UpdateStockTransferInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var notes = Text(input.Notes, "notes", required: false);
        RequireLines(input.Lines);
        RequireDifferentEndpoints(input.SourceLocationId, input.DestinationLocationId);

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        var transfer = await LockAndLoadAsync(id, ct);
        if (transfer is null) return null;
        EnsureStatus(transfer, StockTransferStatus.Draft);

        // The caller must be able to work with the draft as it stands and with the endpoints it is moved to.
        var (oldSource, oldDestination) = await LoadEndpointsAsync(transfer, ct);
        await EnsureFitAsync("StockTransfers.Create", Fit.Either, oldSource, oldDestination, ct);

        await StockLocks.LockProductsKeyShareAsync(db, input.Lines.Select(l => l.ProductId), ct);

        var (source, destination, sourceBranch, destinationBranch) = await ResolveEndpointsAsync(input.SourceLocationId, input.DestinationLocationId, ct);
        await EnsureFitAsync("StockTransfers.Create", Fit.Either, source, destination, ct);
        await StockLocks.LockLocationsKeyShareAsync(db, [source.Id, destination.Id], ct);
        await ResolveEndpointsAsync(input.SourceLocationId, input.DestinationLocationId, ct);

        var lines = await BuildRequestLinesAsync(transfer.Id, input.Lines, ct);

        // Delete first: the (TransferId, LineNo) unique index would otherwise see old and new rows together.
        db.StockTransferLines.RemoveRange(transfer.Lines.ToList());
        await db.SaveChangesAsync(ct);

        transfer.SourceLocationId = source.Id;
        transfer.DestinationLocationId = destination.Id;
        transfer.SourceBranchId = sourceBranch;
        transfer.DestinationBranchId = destinationBranch;
        transfer.Notes = notes;
        // Add explicitly: the new lines carry preset ids, so collection fix-up would treat them as existing (Modified) rows.
        db.StockTransferLines.AddRange(lines);

        Audit(userId, correlationId, AuditActions.StockTransferUpdated, transfer, StockTransferStatus.Draft, Snapshot(transfer));
        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.StockTransfer, transfer.Id, _ => transfer.Notes);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(transfer);
    }

    public Task<StockTransfer?> SubmitAsync(Guid id, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        TransitionAsync(id, userId, correlationId, StockTransferStatus.Requested, [StockTransferStatus.Draft], "StockTransfers.Create", Fit.Either, AuditActions.StockTransferSubmitted, null,
            (t, now) => StampSubmitAsync(t, userId, now, ct), ct, alsoDone: StockTransferStatus.AwaitingRequesterApproval);

    // Submit stamps + the policy snapshots (FI-D46 separation, FI-D48/D49 value routing): later setting or cost changes never re-route a pending request.
    private async Task StampSubmitAsync(StockTransfer t, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var policy = await db.BusinessSettings.AsNoTracking().Where(s => s.CompanyId == companyId)
            .Select(s => new { s.TransferApprovalSeparationOfDuties, s.TransferRequesterApprovalThreshold }).SingleOrDefaultAsync(ct);
        t.SubmittedAt = now;
        t.SubmittedByUserId = userId;
        // No settings row = both off (as FI-D39); every real company has a row.
        t.RequireApprovalSeparation = policy?.TransferApprovalSeparationOfDuties ?? false;
        t.EstimatedValue = await EstimateValueAsync(t.SourceLocationId, t.Lines, ct);
        t.RequiresRequesterApproval = policy?.TransferRequesterApprovalThreshold is { } threshold && t.EstimatedValue >= threshold;
        t.Status = t.RequiresRequesterApproval ? StockTransferStatus.AwaitingRequesterApproval : StockTransferStatus.Requested;
    }

    // FI-D49: sum of requested base qty x the source location's moving average cost (0 when the source holds no stock row), base currency, 2 dp.
    private async Task<decimal> EstimateValueAsync(Guid sourceLocationId, IEnumerable<StockTransferLine> lines, CancellationToken ct)
    {
        var list = lines.ToList();
        var productIds = list.Select(l => l.ProductId).Distinct().ToList();
        var costs = await db.StockItems.AsNoTracking().Where(i => i.StockLocationId == sourceLocationId && productIds.Contains(i.ProductId))
            .Select(i => new { i.ProductId, i.AverageCost }).ToDictionaryAsync(i => i.ProductId, i => i.AverageCost, ct);
        var value = list.Sum(l => l.RequestedBaseQty * (costs.TryGetValue(l.ProductId, out var c) ? c : 0m));
        return Math.Round(value, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>FI-D48 level 1: an approver of the requesting (destination) branch confirms the need; the request then waits for the source.</summary>
    public Task<StockTransfer?> RequesterApproveAsync(Guid id, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        TransitionAsync(id, userId, correlationId, StockTransferStatus.Requested, [StockTransferStatus.AwaitingRequesterApproval], "StockTransfers.ApproveRequest", Fit.Destination,
            AuditActions.StockTransferRequesterApproved, null,
            (t, now) =>
            {
                EnsureNotMaker(t, userId);
                t.Status = StockTransferStatus.Requested;
                t.RequesterApprovedAt = now;
                t.RequesterApprovedByUserId = userId;
                return Task.CompletedTask;
            }, ct, isReplay: t => t.Status == StockTransferStatus.Requested && t.RequesterApprovedAt is not null);

    /// <summary>FI-D48 level 1 rejection: ends the request (reason required), like a source-branch rejection.</summary>
    public Task<StockTransfer?> RequesterRejectAsync(Guid id, string reason, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true)!;
        return TransitionAsync(id, userId, correlationId, StockTransferStatus.Rejected, [StockTransferStatus.AwaitingRequesterApproval], "StockTransfers.ApproveRequest", Fit.Destination,
            AuditActions.StockTransferRejected, text,
            (t, now) =>
            {
                t.Status = StockTransferStatus.Rejected;
                t.RejectedAt = now;
                t.RejectedByUserId = userId;
                t.RejectionReason = text;
                return Task.CompletedTask;
            }, ct, isReplay: t => t.Status == StockTransferStatus.Rejected && t.RequiresRequesterApproval && t.RequesterApprovedAt is null && t.ApprovedAt is null);
    }

    // FI-D46 maker-checker, for either approval level.
    private static void EnsureNotMaker(StockTransfer t, Guid userId)
    {
        if (t.RequireApprovalSeparation && (t.CreatedByUserId == userId || t.SubmittedByUserId == userId))
        {
            throw new DomainValidationException("status",
                "Separation of duties: the person who created or submitted this request cannot approve it. Ask another approver.");
        }
    }

    public Task<StockTransfer?> ApproveAsync(Guid id, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        ApproveAsync(id, new ApproveStockTransferInput(), userId, correlationId, ct);

    public async Task<StockTransfer?> ApproveAsync(Guid id, ApproveStockTransferInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        var lines = input.Lines ?? [];
        var duplicate = lines.GroupBy(l => l.LineId).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new DomainValidationException("lines", "Each line can be listed only once.");
        var reason = Text(input.Reason, "reason", required: false, MaxCloseReason);

        // Units for the entered-decimals check are loaded before the header lock (read-only, immutable once referenced by history).
        var transferLines = await db.StockTransferLines.AsNoTracking().Where(l => l.TransferId == id)
            .Select(l => new { l.Id, l.ProductId, l.ProductUnitId }).ToListAsync(ct);
        var (products, units) = await LoadProductsAndUnitsAsync(transferLines.Select(l => l.ProductId), transferLines.Select(l => l.ProductUnitId), ct);

        return await TransitionAsync(id, userId, correlationId, StockTransferStatus.Approved, [StockTransferStatus.Requested], "StockTransfers.Approve", Fit.Source,
            AuditActions.StockTransferApproved, reason,
            (t, now) =>
            {
                EnsureNotMaker(t, userId);
                // FI-D51: the two levels are two different people, whatever the separation setting says.
                if (t.RequiresRequesterApproval && t.RequesterApprovedByUserId == userId)
                {
                    throw new DomainValidationException("status",
                        "Two-level approval: you approved this request for the requesting branch; another approver must approve it for the source branch.");
                }

                var approved = new Dictionary<Guid, (decimal Qty, decimal Base)>();
                for (var i = 0; i < lines.Count; i++)
                {
                    var field = $"lines[{i}].quantity";
                    var line = t.Lines.SingleOrDefault(l => l.Id == lines[i].LineId)
                        ?? throw new DomainValidationException($"lines[{i}].lineId", "This line is not part of the transfer.");
                    var qty = lines[i].Quantity;
                    if (qty < 0) throw new DomainValidationException(field, "The approved quantity cannot be negative.");
                    if (qty > line.RequestedQty) throw new DomainValidationException(field, $"The approved quantity cannot exceed the requested {line.RequestedQty:0.###} {line.UnitCode}.");
                    // As requested = the line's own snapshot (never re-validated against a unit changed since); 0 needs no conversion.
                    var baseQty = qty == line.RequestedQty ? line.RequestedBaseQty
                        : qty == 0 ? 0m : ConvertEntered(units[line.ProductUnitId], products[line.ProductId], qty, field);
                    approved[line.Id] = (qty, baseQty);
                }

                var reduced = t.Lines.Any(l => approved.TryGetValue(l.Id, out var a) && a.Base < l.RequestedBaseQty);
                if (reduced && reason is null) throw new DomainValidationException("reason", "Give a reason for approving less than requested.");
                if (t.Lines.All(l => approved.TryGetValue(l.Id, out var a) && a.Base == 0m))
                {
                    throw new DomainValidationException("lines", "Every line is approved at 0; reject the request instead.");
                }

                foreach (var line in t.Lines)
                {
                    var (qty, baseQty) = approved.TryGetValue(line.Id, out var a) ? a : (line.RequestedQty, line.RequestedBaseQty);
                    line.ApprovedQty = qty;
                    line.ApprovedBaseQty = baseQty;
                    // Nothing is allocated, dispatched or closed on a Requested transfer, so the cut is the whole closed quantity.
                    line.ClosedBaseQty = line.RequestedBaseQty - baseQty;
                }
                t.ApprovalAdjustmentReason = reduced ? reason : null;
                t.Status = StockTransferStatus.Approved;
                t.ApprovedAt = now;
                t.ApprovedByUserId = userId;
                return Task.CompletedTask;
            }, ct, aiAssistedFields: input.AiAssistedFields, aiSavedValue: t => t.ApprovalAdjustmentReason);
    }

    public Task<StockTransfer?> RejectAsync(Guid id, string reason, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true)!;
        return TransitionAsync(id, userId, correlationId, StockTransferStatus.Rejected, [StockTransferStatus.Requested], "StockTransfers.Approve", Fit.Source, AuditActions.StockTransferRejected, text,
            (t, now) =>
            {
                t.Status = StockTransferStatus.Rejected;
                t.RejectedAt = now;
                t.RejectedByUserId = userId;
                t.RejectionReason = text;
            }, ct);
    }

    public Task<StockTransfer?> CancelAsync(Guid id, string reason, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true)!;
        return TransitionAsync(id, userId, correlationId, StockTransferStatus.Cancelled, [StockTransferStatus.Draft, StockTransferStatus.AwaitingRequesterApproval, StockTransferStatus.Requested, StockTransferStatus.Approved],
            "StockTransfers.Cancel", Fit.Either, AuditActions.StockTransferCancelled, text,
            (t, now) =>
            {
                // FI-D33: an allocation not yet dispatched holds a reservation; release it (cancel the allocation / shipment) first.
                if (t.Lines.Any(l => l.AllocatedBaseQty > l.DispatchedBaseQty))
                {
                    throw new DomainValidationException("status", "Stock is allocated to a shipment for this request; release the allocation before cancelling it.");
                }
                t.Status = StockTransferStatus.Cancelled;
                t.CancelledAt = now;
                t.CancelledByUserId = userId;
                t.CancellationReason = text;
            }, ct);
    }

    public Task<StockTransfer?> CloseAsync(Guid id, string reason, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        var text = Text(reason, "reason", required: true, MaxCloseReason)!;
        return TransitionAsync(id, userId, correlationId, StockTransferStatus.Closed, [StockTransferStatus.Approved, StockTransferStatus.PartiallyFulfilled],
            "StockTransfers.Approve", Fit.Source, AuditActions.StockTransferClosed, text,
            (t, now) =>
            {
                // FI-D26/FI-D27: closing is only meaningful once something shipped, and never while an allocation is still outstanding.
                if (!t.Lines.Any(l => l.DispatchedBaseQty > 0))
                {
                    throw new DomainValidationException("status", "Nothing has been dispatched on this transfer yet; cancel it instead of closing it.");
                }
                if (!t.Lines.Any(l => l.RequestedBaseQty - l.ClosedBaseQty - l.DispatchedBaseQty > 0))
                {
                    throw new DomainValidationException("status", "Nothing remains to be closed on this transfer.");
                }
                if (t.Lines.Any(l => l.AllocatedBaseQty > l.DispatchedBaseQty))
                {
                    throw new DomainValidationException("status", "Some allocated quantity has not been dispatched yet; dispatch or release the allocation before closing.");
                }
                foreach (var line in t.Lines) line.ClosedBaseQty = line.RequestedBaseQty - line.DispatchedBaseQty;
                t.Status = StockTransferStatus.Closed;
                t.ClosedAt = now;
                t.ClosedByUserId = userId;
                t.ClosureReason = text;
            }, ct);
    }

    private Task<StockTransfer?> TransitionAsync(
        Guid id, Guid userId, string? correlationId, StockTransferStatus target, StockTransferStatus[] allowedFrom, string permissionCode, Fit fit,
        string auditAction, string? reason, Action<StockTransfer, DateTimeOffset> apply, CancellationToken ct) =>
        TransitionAsync(id, userId, correlationId, target, allowedFrom, permissionCode, fit, auditAction, reason,
            (t, now) => { apply(t, now); return Task.CompletedTask; }, ct, alsoDone: null);

    // Header lock → reload → transition + fit check → stamp. No stock is touched, so no stock locks.
    private async Task<StockTransfer?> TransitionAsync(
        Guid id, Guid userId, string? correlationId, StockTransferStatus target, StockTransferStatus[] allowedFrom, string permissionCode, Fit fit,
        string auditAction, string? reason, Func<StockTransfer, DateTimeOffset, Task> apply, CancellationToken ct, StockTransferStatus? alsoDone = null,
        Func<StockTransfer, bool>? isReplay = null,
        IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? aiAssistedFields = null, Func<StockTransfer, string?>? aiSavedValue = null)
    {
        await using var transaction = await StockLocks.BeginAsync(db, ct);

        var transfer = await LockAndLoadAsync(id, ct);
        if (transfer is null) return null;
        // Idempotent by state (D6): repeating the call on a transfer already in the target state changes nothing and
        // returns it as is (after the same fit check, so the answer reveals nothing to a caller who may not act).
        // alsoDone: a transition with two possible outcomes (submit -> Requested or AwaitingRequesterApproval) replays from either.
        // isReplay: when the target status alone does not prove that this operation happened (FI-D48 level 1: a plain Requested or a source rejection is not a replay).
        var alreadyDone = isReplay?.Invoke(transfer) ?? (transfer.Status == target || (alsoDone is { } other && transfer.Status == other));
        if (!alreadyDone) EnsureStatus(transfer, allowedFrom);

        var (source, destination) = await LoadEndpointsAsync(transfer, ct);
        var decision = (permissionCode == "StockTransfers.Approve" && fit == Fit.Source) || (permissionCode == "StockTransfers.ApproveRequest" && fit == Fit.Destination);
        if (decision)
        {
            try
            {
                await EnsureFitAsync(permissionCode, fit, source, destination, ct);
            }
            catch (DomainValidationException)
            {
                throw new DomainValidationException(LocationField, fit == Fit.Source
                    ? await NotTheApproverMessageAsync(transfer, ct)
                    : await NotTheRequesterMessageAsync(transfer, ct));
            }
        }
        else
        {
            await EnsureFitAsync(permissionCode, fit, source, destination, ct);
        }
        if (alreadyDone) return Finish(transfer);

        var before = transfer.Status;
        await apply(transfer, DateTimeOffset.UtcNow);
        Audit(userId, correlationId, auditAction, transfer, before, Snapshot(transfer), reason);
        if (aiSavedValue is not null) AiAssistAudit.Append(db, userId, correlationId, aiAssistedFields, AuditTargets.StockTransfer, transfer.Id, _ => aiSavedValue(transfer));
        await NotifyTransitionAsync(transfer, before, auditAction, reason, ct);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Finish(transfer);
    }

    // Notifications (NT-D10, NT-D38): raised in the same unit of work as the transition; the actor is excluded by the publisher.
    // Maker-checker (FI-D46) and two-different-approvers (FI-D51) users never get the approval item (ExcludedUserIds).
    private async Task NotifyTransitionAsync(StockTransfer t, StockTransferStatus before, string auditAction, string? reason, CancellationToken ct)
    {
        if (notifications is null) return;
        var doc = NotificationHooks.TransferDoc(t);
        Guid?[] both = NotificationHooks.TransferBranches(t);
        Guid?[] makerChecker = t.RequireApprovalSeparation ? [t.CreatedByUserId, t.SubmittedByUserId] : [];

        switch (auditAction)
        {
            case AuditActions.StockTransferSubmitted:
                if (t.Status == StockTransferStatus.AwaitingRequesterApproval)
                {
                    await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.TransferRequesterApprovalNeeded, NotificationCategories.Stock,
                        NotificationActionTypes.TransferApproveRequest, ["StockTransfers.ApproveRequest"], [t.DestinationBranchId], t.DestinationBranchId, doc,
                        NotificationDocumentTypes.StockTransfer, t.Id, NotificationHooks.TransferPayload(t), makerChecker), ct);
                }
                else
                {
                    await RaiseSourceApprovalAsync(t, doc, makerChecker, ct);
                }
                break;

            case AuditActions.StockTransferRequesterApproved:
                await notifications.CloseAsync(t.Id, ct, NotificationActionTypes.TransferApproveRequest);
                await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.TransferRequesterApproved, NotificationCategories.Stock,
                    ["StockTransfers.View"], both, t.DestinationBranchId, doc, NotificationHooks.TransferPayload(t)), ct);
                // FI-D51: the level-1 approver never approves the same request again.
                await RaiseSourceApprovalAsync(t, doc, [.. makerChecker, t.RequesterApprovedByUserId], ct);
                break;

            case AuditActions.StockTransferApproved:
                await notifications.CloseAsync(t.Id, ct, NotificationActionTypes.TransferApprove);
                await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.TransferApproved, NotificationCategories.Stock,
                    ["StockTransfers.View"], both, t.SourceBranchId, doc, NotificationHooks.TransferPayload(t, t.ApprovalAdjustmentReason)), ct);
                await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.TransferDispatchNeeded, NotificationCategories.Stock,
                    NotificationActionTypes.TransferDispatch, ["StockTransfers.Dispatch", "Shipments.Plan"], [t.SourceBranchId], t.SourceBranchId, doc,
                    NotificationDocumentTypes.StockTransfer, t.Id, NotificationHooks.TransferPayload(t)), ct);
                break;

            case AuditActions.StockTransferRejected:
                await notifications.CloseAsync(t.Id, ct, NotificationActionTypes.TransferApproveRequest, NotificationActionTypes.TransferApprove);
                await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.TransferRejected, NotificationCategories.Stock,
                    ["StockTransfers.View"], both, t.SourceBranchId, doc, NotificationHooks.TransferPayload(t, reason), warning: true), ct);
                break;

            case AuditActions.StockTransferCancelled:
                await notifications.CloseAsync(t.Id, ct, NotificationActionTypes.TransferApproveRequest, NotificationActionTypes.TransferApprove, NotificationActionTypes.TransferDispatch);
                // A draft was never announced, so nobody needs to hear it was cancelled.
                if (before != StockTransferStatus.Draft)
                {
                    await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.TransferCancelled, NotificationCategories.Stock,
                        ["StockTransfers.View"], both, t.SourceBranchId, doc, NotificationHooks.TransferPayload(t, reason)), ct);
                }
                break;

            case AuditActions.StockTransferClosed:
                await notifications.CloseAsync(t.Id, ct, NotificationActionTypes.TransferApproveRequest, NotificationActionTypes.TransferApprove, NotificationActionTypes.TransferDispatch);
                await notifications.PublishEventAsync(NotificationHooks.Fyi(NotificationTypes.TransferClosed, NotificationCategories.Stock,
                    ["StockTransfers.View"], both, t.SourceBranchId, doc, NotificationHooks.TransferPayload(t, reason)), ct);
                break;
        }
    }

    private Task RaiseSourceApprovalAsync(StockTransfer t, NotificationDocument doc, IEnumerable<Guid?> excluded, CancellationToken ct) =>
        notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.TransferRequested, NotificationCategories.Stock,
            NotificationActionTypes.TransferApprove, ["StockTransfers.Approve"], [t.SourceBranchId], t.SourceBranchId, doc,
            NotificationDocumentTypes.StockTransfer, t.Id, NotificationHooks.TransferPayload(t), excluded), ct);

    // The caller can read the transfer (it loaded through the branch filter), so naming its source branch reveals nothing new.
    private async Task<string> NotTheApproverMessageAsync(StockTransfer transfer, CancellationToken ct)
    {
        var name = transfer.SourceBranchId is { } b
            ? await db.Branches.AsNoTracking().Where(x => x.Id == b).Select(x => x.Name).SingleOrDefaultAsync(ct)
            : null;
        return name is null
            ? "Only an approver with company-level access can approve, reject or close this request: its stock leaves a company-level location."
            : $"Only the source branch ({name}) can approve, reject or close this request. Switch to {name}, or ask its approver.";
    }

    private async Task<string> NotTheRequesterMessageAsync(StockTransfer transfer, CancellationToken ct)
    {
        var name = transfer.DestinationBranchId is { } b
            ? await db.Branches.AsNoTracking().Where(x => x.Id == b).Select(x => x.Name).SingleOrDefaultAsync(ct)
            : null;
        return name is null
            ? "Only an approver with company-level access can approve or reject this request for the requesting side: it goes to a company-level location."
            : $"Only the requesting branch ({name}) can approve or reject this request at this stage. Switch to {name}, or ask its approver.";
    }

    public async Task<bool> FitsRequesterApproverAsync(StockTransfer transfer, CancellationToken ct = default)
    {
        var (source, destination) = await LoadEndpointsAsync(transfer, ct);
        try
        {
            await EnsureFitAsync("StockTransfers.ApproveRequest", Fit.Destination, source, destination, ct);
            return true;
        }
        catch (DomainValidationException)
        {
            return false;
        }
    }

    public async Task<bool> FitsApproverAsync(StockTransfer transfer, CancellationToken ct = default)
    {
        var (source, destination) = await LoadEndpointsAsync(transfer, ct);
        try
        {
            await EnsureFitAsync("StockTransfers.Approve", Fit.Source, source, destination, ct);
            return true;
        }
        catch (DomainValidationException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ dispatch

    // FI-D3/FI-D34 (Phase 05): dispatch only happens through a shipment (POST /shipments/{id}/dispatch). Transfers already dispatched by the
    // legacy path (Dispatched / PartiallyReceived) still complete through receive / resolve below.
    public Task<StockTransfer?> DispatchAsync(Guid id, DispatchStockTransferInput input, Guid userId, string? correlationId = null, CancellationToken ct = default) =>
        Task.FromException<StockTransfer?>(new DomainValidationException("status", "Dispatch through a shipment: plan a shipment, allocate this request, load it and dispatch the shipment."));

    // ------------------------------------------------------------------ receive

    public async Task<StockTransferReceiptResult?> ReceiveAsync(Guid id, ReceiveStockTransferInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var notes = Text(input.Notes, "notes", required: false);
        if (input.Lines is null || input.Lines.Count == 0)
        {
            throw new DomainValidationException("lines", "Enter the quantities received.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.StockTransferReceipt, input.IdempotencyKey, ct) is { } existingReceiptId)
        {
            return await ReplayReceiptAsync(id, existingReceiptId, ct);
        }

        var transfer = await LockAndLoadAsync(id, ct);
        if (transfer is null) return null;
        EnsureStatus(transfer, StockTransferStatus.Dispatched, StockTransferStatus.PartiallyReceived);

        var (source, destination) = await LoadEndpointsAsync(transfer, ct);
        await EnsureFitAsync("StockTransfers.Receive", Fit.Destination, source, destination, ct);

        // Request shape; lines with nothing to record are skipped.
        var byLine = transfer.Lines.ToDictionary(l => l.Id);
        var seen = new HashSet<Guid>();
        var received = new List<(int Index, StockTransferLine Line, ReceiveStockTransferLineInput Input)>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!byLine.TryGetValue(li.LineId, out var line)) throw new DomainValidationException($"lines[{i}].lineId", "This line does not belong to the transfer.");
            if (!seen.Add(li.LineId)) throw new DomainValidationException($"lines[{i}].lineId", "This line appears more than once.");
            if (li.AcceptedQuantity < 0) throw new DomainValidationException($"lines[{i}].acceptedQuantity", "Quantity cannot be negative.");
            if (li.DamagedQuantity < 0) throw new DomainValidationException($"lines[{i}].damagedQuantity", "Quantity cannot be negative.");
            if (li.AcceptedQuantity == 0 && li.DamagedQuantity == 0) continue;
            received.Add((i, line, li));
        }
        if (received.Count == 0)
        {
            throw new DomainValidationException("lines", "Enter an accepted or damaged quantity for at least one line.");
        }

        await StockLocks.LockProductsKeyShareAsync(db, received.Select(r => r.Line.ProductId), ct);

        var (products, units) = await LoadProductsAndUnitsAsync(received.Select(r => r.Line.ProductId), received.Select(r => r.Input.ProductUnitId), ct);
        var prepared = new List<(int Index, StockTransferLine Line, ProductUnit Unit, decimal Accepted, decimal AcceptedBase, decimal Damaged, decimal DamagedBase)>();
        foreach (var (index, line, li) in received)
        {
            var unit = RequireUnit(units, li.ProductUnitId, line.ProductId, $"lines[{index}].productUnitId");
            var product = products[line.ProductId];
            var acceptedBase = ConvertEntered(unit, product, li.AcceptedQuantity, $"lines[{index}].acceptedQuantity");
            var damagedBase = ConvertEntered(unit, product, li.DamagedQuantity, $"lines[{index}].damagedQuantity");

            var outstanding = Outstanding(line);
            if (acceptedBase + damagedBase > outstanding)
            {
                throw new DomainValidationException($"lines[{index}].acceptedQuantity",
                    $"Only {StockQuantity.Format(outstanding)} {product.BaseUnit.ShortCode} of {product.Name} is still outstanding on this transfer.");
            }
            prepared.Add((index, line, unit, li.AcceptedQuantity, acceptedBase, li.DamagedQuantity, damagedBase));
        }

        await StockLocks.LockLocationsKeyShareAsync(db, [transfer.DestinationLocationId, transfer.TransitLocationId], ct);
        await EnsureLocationActiveAsync(transfer.DestinationLocationId, ct);

        var items = await StockLocks.EnsureAndLockStockItemsAsync(db,
            prepared.SelectMany(p => new[] { (transfer.DestinationLocationId, p.Line.ProductId), (transfer.TransitLocationId, p.Line.ProductId) }), ct);
        var batches = await LoadBatchesAsync(prepared.SelectMany(p => p.Line.Batches.Where(b => b.ConsignmentLineId == null)).Select(b => b.PurchaseBatchId), ct);

        var receipt = new StockTransferReceipt
        {
            Id = Guid.NewGuid(),
            TransferId = transfer.Id,
            Sequence = NextSequence(transfer),
            Kind = StockTransferReceiptKind.Receipt,
            At = DateTimeOffset.UtcNow,
            ByUserId = userId,
            Notes = notes,
        };

        foreach (var (index, line, unit, accepted, acceptedBase, damaged, damagedBase) in prepared)
        {
            var transitItem = items[(transfer.TransitLocationId, line.ProductId)];
            var destinationItem = items[(transfer.DestinationLocationId, line.ProductId)];

            if (acceptedBase > 0)
            {
                var draws = TakeOutstanding(line, batches, acceptedBase);
                foreach (var (row, batch, take) in draws)
                {
                    await StockPosting.MoveBatchAsync(db, transitItem, destinationItem, batch, take, ct);
                    row.ReceivedBaseQty += take;
                    var entered = draws.Count == 1 ? accepted : (decimal?)null;
                    db.StockMovements.Add(Movement(userId, transfer, line, StockMovementType.TransferOut, transfer.TransitLocationId, batch.Id, -take, unit.Id, unit.Unit.ShortCode, unit.ConversionFactorToBase, entered, null));
                    db.StockMovements.Add(Movement(userId, transfer, line, StockMovementType.TransferIn, transfer.DestinationLocationId, batch.Id, take, unit.Id, unit.Unit.ShortCode, unit.ConversionFactorToBase, entered, null));
                }
                line.ReceivedBaseQty += acceptedBase;
            }

            if (damagedBase > 0)
            {
                // Damaged goods never enter destination stock (O2): written off from Transit, traceable on the transfer.
                var draws = TakeOutstanding(line, batches, damagedBase);
                foreach (var (row, batch, take) in draws)
                {
                    await StockPosting.IssueFromBatchAsync(db, transitItem, batch, take, ct);
                    row.DamagedBaseQty += take;
                    var entered = draws.Count == 1 ? damaged : (decimal?)null;
                    db.StockMovements.Add(Movement(userId, transfer, line, StockMovementType.Adjustment, transfer.TransitLocationId, batch.Id, -take, unit.Id, unit.Unit.ShortCode, unit.ConversionFactorToBase, entered, AdjustmentType.Damage));
                }
                line.DamagedBaseQty += damagedBase;
            }

            receipt.Lines.Add(new StockTransferReceiptLine
            {
                ReceiptId = receipt.Id,
                TransferLineId = line.Id,
                Kind = StockTransferReceiptKind.Receipt,
                ProductId = line.ProductId,
                ProductUnitId = unit.Id,
                UnitId = unit.UnitId,
                UnitCode = unit.Unit.ShortCode,
                ConversionFactorToBase = unit.ConversionFactorToBase,
                AcceptedQty = accepted,
                AcceptedBaseQty = acceptedBase,
                DamagedQty = damaged,
                DamagedBaseQty = damagedBase,
            });
        }

        db.StockTransferReceipts.Add(receipt);
        var before = transfer.Status;
        CompleteIfSettled(transfer, userId, DateTimeOffset.UtcNow);

        Audit(userId, correlationId, AuditActions.StockTransferReceived, transfer, before, Snapshot(transfer, receiptId: receipt.Id), notes);
        if (notifications is not null)
        {
            var fullyReceived = transfer.Status == StockTransferStatus.Completed;
            await notifications.PublishEventAsync(NotificationHooks.Fyi(fullyReceived ? NotificationTypes.TransferReceived : NotificationTypes.TransferPartiallyReceived,
                NotificationCategories.Stock, ["StockTransfers.View"], NotificationHooks.TransferBranches(transfer), transfer.DestinationBranchId,
                NotificationHooks.TransferDoc(transfer), NotificationHooks.TransferPayload(transfer), warning: !fullyReceived), ct);
            if (fullyReceived)
            {
                await notifications.CloseAsync(transfer.Id, ct, NotificationActionTypes.ShortageResolve);
            }
            else
            {
                // Legacy path: the shortfall waits for a company-level resolve (closed in ResolveAsync). The publisher skips a duplicate open action.
                await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.TransferShortage, NotificationCategories.Stock, NotificationActionTypes.ShortageResolve,
                    ["StockTransfers.Resolve"], NotificationHooks.TransferBranches(transfer), transfer.DestinationBranchId, NotificationHooks.TransferDoc(transfer),
                    NotificationDocumentTypes.StockTransfer, transfer.Id, NotificationHooks.TransferPayload(transfer), warning: true), ct);
            }
        }
        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.StockTransferReceipt, receipt.Id, _ => receipt.Notes);
        Idempotency.Record(db, userId, Idempotency.StockTransferReceipt, input.IdempotencyKey, receipt.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return new StockTransferReceiptResult(Finish(transfer), receipt.Id);
    }

    // ------------------------------------------------------------------ resolve

    public async Task<StockTransferReceiptResult?> ResolveAsync(Guid id, ResolveStockTransferInput input, Guid userId, string? correlationId = null, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Reason);
        var reason = Text(input.Reason, "reason", required: true)!;
        if (input.Lines is null || input.Lines.Count == 0)
        {
            throw new DomainValidationException("lines", "Choose an action for every line that is still outstanding.");
        }

        await using var transaction = await StockLocks.BeginAsync(db, ct);

        if (await Idempotency.FindAsync(db, userId, Idempotency.StockTransferResolve, input.IdempotencyKey, ct) is { } existingReceiptId)
        {
            return await ReplayReceiptAsync(id, existingReceiptId, ct);
        }

        var transfer = await LockAndLoadAsync(id, ct);
        if (transfer is null) return null;
        EnsureStatus(transfer, StockTransferStatus.Dispatched, StockTransferStatus.PartiallyReceived);

        // Resolving is a company-level decision (O4): the permission must be held company-wide.
        if (!await StockLocationRules.HasCompanyLevelAsync(permissions, "StockTransfers.Resolve", ct))
        {
            throw new DomainValidationException(LocationField, "Resolving a transfer requires the permission company-wide.");
        }
        // A write-off or return touches both sides: an AssignedBranches member may resolve only when both endpoints are within its allocation.
        var (resolveSource, resolveDestination) = await LoadEndpointsAsync(transfer, ct);
        await EnsureAccessibleAsync(resolveSource, ct);
        await EnsureAccessibleAsync(resolveDestination, ct);

        var byLine = transfer.Lines.ToDictionary(l => l.Id);
        var actions = new Dictionary<Guid, StockTransferResolution>();
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var li = input.Lines[i];
            if (!byLine.ContainsKey(li.LineId)) throw new DomainValidationException($"lines[{i}].lineId", "This line does not belong to the transfer.");
            if (!Enum.IsDefined(li.Action)) throw new DomainValidationException($"lines[{i}].action", "Choose write-off or return to source.");
            if (!actions.TryAdd(li.LineId, li.Action)) throw new DomainValidationException($"lines[{i}].lineId", "This line appears more than once.");
        }

        var open = transfer.Lines.Where(l => Outstanding(l) > 0).OrderBy(l => l.LineNo).ToList();
        if (open.Any(l => !actions.ContainsKey(l.Id)))
        {
            throw new DomainValidationException("lines", "Choose an action for every line that is still outstanding.");
        }

        await StockLocks.LockProductsKeyShareAsync(db, open.Select(l => l.ProductId), ct);

        await StockLocks.LockLocationsKeyShareAsync(db, [transfer.SourceLocationId, transfer.TransitLocationId], ct);
        if (open.Any(l => actions[l.Id] == StockTransferResolution.ReturnToSource))
        {
            await EnsureLocationActiveAsync(transfer.SourceLocationId, ct);
        }

        var keys = new List<(Guid, Guid)>();
        foreach (var line in open)
        {
            keys.Add((transfer.TransitLocationId, line.ProductId));
            if (actions[line.Id] == StockTransferResolution.ReturnToSource) keys.Add((transfer.SourceLocationId, line.ProductId));
        }
        var items = await StockLocks.EnsureAndLockStockItemsAsync(db, keys, ct);
        var batches = await LoadBatchesAsync(open.SelectMany(l => l.Batches.Where(b => b.ConsignmentLineId == null)).Select(b => b.PurchaseBatchId), ct);

        var receipt = new StockTransferReceipt
        {
            Id = Guid.NewGuid(),
            TransferId = transfer.Id,
            Sequence = NextSequence(transfer),
            Kind = StockTransferReceiptKind.Resolution,
            At = DateTimeOffset.UtcNow,
            ByUserId = userId,
            Notes = reason,
        };

        foreach (var line in open)
        {
            var outstanding = Outstanding(line);
            var action = actions[line.Id];
            var transitItem = items[(transfer.TransitLocationId, line.ProductId)];
            var unitId = line.DispatchProductUnitId!.Value;
            var unitCode = line.DispatchUnitCode!;
            var factor = line.DispatchFactor!.Value;

            foreach (var (row, batch, take) in TakeOutstanding(line, batches, outstanding))
            {
                if (action == StockTransferResolution.WriteOff)
                {
                    await StockPosting.IssueFromBatchAsync(db, transitItem, batch, take, ct);
                    row.WrittenOffBaseQty += take;
                    db.StockMovements.Add(Movement(userId, transfer, line, StockMovementType.Adjustment, transfer.TransitLocationId, batch.Id, -take, unitId, unitCode, factor, null, AdjustmentType.Loss));
                }
                else
                {
                    await StockPosting.MoveBatchAsync(db, transitItem, items[(transfer.SourceLocationId, line.ProductId)], batch, take, ct);
                    row.ReturnedBaseQty += take;
                    db.StockMovements.Add(Movement(userId, transfer, line, StockMovementType.TransferOut, transfer.TransitLocationId, batch.Id, -take, unitId, unitCode, factor, null, null));
                    db.StockMovements.Add(Movement(userId, transfer, line, StockMovementType.TransferIn, transfer.SourceLocationId, batch.Id, take, unitId, unitCode, factor, null, null));
                }
            }

            if (action == StockTransferResolution.WriteOff) line.WrittenOffBaseQty += outstanding;
            else line.ReturnedBaseQty += outstanding;

            // Resolution lines carry the line's dispatch unit snapshot; only written-off / returned are non-zero.
            receipt.Lines.Add(new StockTransferReceiptLine
            {
                ReceiptId = receipt.Id,
                TransferLineId = line.Id,
                Kind = StockTransferReceiptKind.Resolution,
                ProductId = line.ProductId,
                ProductUnitId = unitId,
                UnitId = line.DispatchUnitId!.Value,
                UnitCode = unitCode,
                ConversionFactorToBase = factor,
                WrittenOffBaseQty = action == StockTransferResolution.WriteOff ? outstanding : 0,
                ReturnedBaseQty = action == StockTransferResolution.ReturnToSource ? outstanding : 0,
            });
        }

        db.StockTransferReceipts.Add(receipt);
        var before = transfer.Status;
        CompleteIfSettled(transfer, userId, DateTimeOffset.UtcNow);

        Audit(userId, correlationId, AuditActions.StockTransferResolved, transfer, before, Snapshot(transfer, receiptId: receipt.Id), reason);
        if (notifications is not null)
        {
            await notifications.CloseAsync(transfer.Id, ct, NotificationActionTypes.ShortageResolve);
            var wroteOff = actions.Values.Any(a => a == StockTransferResolution.WriteOff);
            await notifications.PublishEventAsync(NotificationHooks.Fyi(wroteOff ? NotificationTypes.TransferShortageWrittenOff : NotificationTypes.TransferClosed,
                NotificationCategories.Stock, ["StockTransfers.View"], NotificationHooks.TransferBranches(transfer), transfer.DestinationBranchId,
                NotificationHooks.TransferDoc(transfer), NotificationHooks.TransferPayload(transfer, reason, new { outcome = wroteOff ? "written-off" : "returned-to-source" }),
                warning: wroteOff), ct);
        }
        AiAssistAudit.Append(db, userId, correlationId, input.AiAssistedFields, AuditTargets.StockTransfer, transfer.Id, _ => reason);
        Idempotency.Record(db, userId, Idempotency.StockTransferResolve, input.IdempotencyKey, receipt.Id);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return new StockTransferReceiptResult(Finish(transfer), receipt.Id);
    }

    // ------------------------------------------------------------------ shared helpers

    private static decimal Outstanding(StockTransferLine l) =>
        l.DispatchedBaseQty - l.ReceivedBaseQty - l.DamagedBaseQty - l.WrittenOffBaseQty - l.ReturnedBaseQty - l.AcceptedCorrectionBaseQty;

    private static decimal Outstanding(StockTransferLineBatch b) =>
        b.DispatchedBaseQty - b.ReceivedBaseQty - b.DamagedBaseQty - b.WrittenOffBaseQty - b.ReturnedBaseQty - b.AcceptedCorrectionBaseQty;

    // Draws from the line's own batch rows outstanding in dispatch (FIFO) order - never from the shared Transit balance, so
    // concurrent transfers of the same product cannot swap batches. Plans only; the caller bumps the counters after posting.
    private static List<(StockTransferLineBatch Row, PurchaseBatch Batch, decimal Qty)> TakeOutstanding(
        StockTransferLine line, IReadOnlyDictionary<Guid, PurchaseBatch> batches, decimal baseQty)
    {
        var draws = new List<(StockTransferLineBatch, PurchaseBatch, decimal)>();
        var remaining = baseQty;
        foreach (var row in line.Batches.Where(b => b.ConsignmentLineId == null).OrderBy(b => batches[b.PurchaseBatchId].CreatedAt).ThenBy(b => batches[b.PurchaseBatchId].BatchSequence))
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
            throw new InvalidOperationException($"Transfer line {line.Id} has {remaining} less in its batches than its counters claim.");
        }
        return draws;
    }

    private static int NextSequence(StockTransfer transfer) => transfer.Receipts.Count == 0 ? 1 : transfer.Receipts.Max(r => r.Sequence) + 1;

    private void CompleteIfSettled(StockTransfer transfer, Guid userId, DateTimeOffset now)
    {
        if (transfer.Lines.All(l => Outstanding(l) == 0))
        {
            transfer.Status = StockTransferStatus.Completed;
            transfer.CompletedAt = now;
            transfer.CompletedByUserId = userId;
        }
        else
        {
            transfer.Status = StockTransferStatus.PartiallyReceived;
        }
    }

    private async Task<StockTransferReceiptResult> ReplayReceiptAsync(Guid transferId, Guid receiptId, CancellationToken ct)
    {
        var receipt = await db.StockTransferReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == receiptId, ct);
        if (receipt is null || receipt.TransferId != transferId)
        {
            throw new DomainValidationException("IdempotencyKey", "This key was already used for a different transfer.");
        }
        var transfer = await LoadGraphAsync(transferId, ct)
            ?? throw new DomainValidationException("IdempotencyKey", "This request was already processed, but its result is no longer visible with your current branch access.");
        return new StockTransferReceiptResult(transfer, receiptId);
    }

    private IQueryable<StockTransfer> Graph() => db.StockTransfers
        .Include(t => t.Lines).ThenInclude(l => l.Batches)
        .Include(t => t.Receipts).ThenInclude(r => r.Lines)
        .AsSplitQuery();

    private async Task<StockTransfer?> LoadGraphAsync(Guid id, CancellationToken ct)
    {
        var transfer = await Graph().SingleOrDefaultAsync(t => t.Id == id, ct);
        return transfer is null ? null : Finish(transfer);
    }

    // Header FOR UPDATE, then the tracked graph (the Branch filter hides transfers of other branches: null = 404).
    private async Task<StockTransfer?> LockAndLoadAsync(Guid id, CancellationToken ct)
    {
        if (!await StockLocks.LockTransferAsync(db, id, ct)) return null;
        var transfer = await Graph().SingleOrDefaultAsync(t => t.Id == id, ct);
        return transfer is null ? null : Finish(transfer);
    }

    private static StockTransfer Finish(StockTransfer transfer)
    {
        transfer.Lines.Sort((a, b) => a.LineNo.CompareTo(b.LineNo));
        transfer.Receipts.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
        return transfer;
    }

    private static void EnsureStatus(StockTransfer transfer, params StockTransferStatus[] allowed)
    {
        if (!allowed.Contains(transfer.Status))
        {
            throw new DomainValidationException("status", $"This transfer is {transfer.Status}; the action needs it to be {string.Join(" or ", allowed)}.");
        }
    }

    private static string? Text(string? value, string field, bool required, int max = MaxText)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (text is null && required) throw new DomainValidationException(field, "Enter a reason.");
        if (text is { } t && t.Length > max) throw new DomainValidationException(field, $"Use at most {max} characters.");
        return text;
    }

    private static void RequireLines(IReadOnlyList<StockTransferLineInput>? lines)
    {
        if (lines is null || lines.Count == 0) throw new DomainValidationException("lines", "Add at least one line.");
    }

    private static void RequireDifferentEndpoints(Guid source, Guid destination)
    {
        if (source == destination) throw new DomainValidationException("destinationLocationId", "Source and destination must be different locations.");
    }

    private async Task<StockLocation> GetTransitAsync(CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        return await db.StockLocations.AsNoTracking().SingleOrDefaultAsync(l => l.CompanyId == companyId && l.LocationType == StockLocationType.Transit, ct)
            ?? throw new InvalidOperationException("The company has no Transit location.");
    }

    // Endpoints: active, non-Transit, in this company (Company filter + CompanyId predicate); the effective branch is the
    // location's own, else an assigned vehicle's AssignedBranchId. An unknown, foreign, inactive or Transit id shares one message.
    private async Task<(StockLocation Source, StockLocation Destination, Guid? SourceBranchId, Guid? DestinationBranchId)> ResolveEndpointsAsync(
        Guid sourceId, Guid destinationId, CancellationToken ct)
    {
        var (source, sourceBranch) = await ResolveEndpointAsync(sourceId, "sourceLocationId", ct);
        var (destination, destinationBranch) = await ResolveEndpointAsync(destinationId, "destinationLocationId", ct);
        return (source, destination, sourceBranch, destinationBranch);
    }

    private async Task<(StockLocation Location, Guid? EffectiveBranchId)> ResolveEndpointAsync(Guid id, string field, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var location = await db.StockLocations.AsNoTracking().SingleOrDefaultAsync(l => l.CompanyId == companyId && l.Id == id, ct);
        if (location is null || !location.IsActive || location.LocationType == StockLocationType.Transit)
        {
            throw new DomainValidationException(field, InvalidLocation);
        }

        var effectiveBranch = location.BranchId;
        if (location.LocationType == StockLocationType.Vehicle)
        {
            var vehicle = await db.Vehicles.AsNoTracking()
                .Where(v => v.CompanyId == companyId && v.StockLocationId == location.Id)
                .Select(v => new { v.AssignedBranchId, v.IsActive })
                .SingleOrDefaultAsync(ct);
            if (vehicle is null || !vehicle.IsActive) throw new DomainValidationException(field, InvalidLocation);
            effectiveBranch ??= vehicle.AssignedBranchId;
        }
        return (location, effectiveBranch);
    }

    private async Task<(StockLocation Source, StockLocation Destination)> LoadEndpointsAsync(StockTransfer transfer, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var ids = new[] { transfer.SourceLocationId, transfer.DestinationLocationId };
        var found = await db.StockLocations.AsNoTracking().Where(l => l.CompanyId == companyId && ids.Contains(l.Id)).ToListAsync(ct);
        return (found.Single(l => l.Id == transfer.SourceLocationId), found.Single(l => l.Id == transfer.DestinationLocationId));
    }

    // Re-read under the location KEY SHARE lock: a deactivation committed in between is seen here.
    private async Task EnsureLocationActiveAsync(Guid locationId, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var active = await db.StockLocations.AsNoTracking().Where(l => l.CompanyId == companyId && l.Id == locationId).Select(l => (bool?)l.IsActive).SingleOrDefaultAsync(ct);
        if (active != true) throw new DomainValidationException(LocationField, InvalidLocation);
    }

    // D7: the permission held company-wide opens the action; otherwise the working branch must fit the endpoint(s) the action concerns.
    private async Task EnsureFitAsync(string permissionCode, Fit rule, StockLocation source, StockLocation destination, CancellationToken ct)
    {
        if (await StockLocationRules.HasCompanyLevelAsync(permissions, permissionCode, ct))
        {
            // A company-level grant opens company-level endpoints and every branch the membership may access — never a branch outside
            // its allocation (arch 13.2: an AssignedBranches member with a company-scope role is still limited to its branches).
            switch (rule)
            {
                case Fit.Source: await EnsureAccessibleAsync(source, ct); break;
                case Fit.Destination: await EnsureAccessibleAsync(destination, ct); break;
                default:
                    if (!await IsAccessibleAsync(source, ct)) await EnsureAccessibleAsync(destination, ct);
                    break;
            }
            return;
        }

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        switch (rule)
        {
            case Fit.Source:
                await StockLocationRules.EnsureFitsAsync(db, source, branch.Id, false, ct);
                break;
            case Fit.Destination:
                await StockLocationRules.EnsureFitsAsync(db, destination, branch.Id, false, ct);
                break;
            default:
                if (!await StockLocationRules.FitsAsync(db, source, branch.Id, false, ct))
                {
                    await StockLocationRules.EnsureFitsAsync(db, destination, branch.Id, false, ct);
                }
                break;
        }
    }

    // Effective owner = location.BranchId ?? the vehicle's assigned branch; company-level (no owner) is accessible to any member.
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
        return owner is not { } b || db.BranchContext.CanAccess(b);
    }

    private async Task EnsureAccessibleAsync(StockLocation location, CancellationToken ct)
    {
        if (!await IsAccessibleAsync(location, ct)) throw new DomainValidationException(LocationField, InvalidLocation);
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

    private async Task<Dictionary<Guid, PurchaseBatch>> LoadBatchesAsync(IEnumerable<Guid> batchIds, CancellationToken ct)
    {
        var ids = batchIds.Distinct().ToList();
        return await db.PurchaseBatches.Where(b => ids.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
    }

    private static ProductUnit RequireUnit(IReadOnlyDictionary<Guid, ProductUnit> units, Guid productUnitId, Guid productId, string field)
    {
        if (!units.TryGetValue(productUnitId, out var unit)) throw new DomainValidationException(field, "Select a valid unit.");
        if (unit.ProductId != productId) throw new DomainValidationException(field, "This unit does not belong to this product.");
        if (!unit.IsActive) throw new DomainValidationException(field, $"{unit.Label ?? unit.Unit.Name} is no longer active.");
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

    private async Task<List<StockTransferLine>> BuildRequestLinesAsync(Guid transferId, IReadOnlyList<StockTransferLineInput> inputs, CancellationToken ct)
    {
        var (products, units) = await LoadProductsAndUnitsAsync(inputs.Select(l => l.ProductId), inputs.Select(l => l.ProductUnitId), ct);
        var subcategoryHsn = await LoadSubcategoryHsnAsync(products.Values, ct);
        var lines = new List<StockTransferLine>();
        for (var i = 0; i < inputs.Count; i++)
        {
            var li = inputs[i];
            if (!products.TryGetValue(li.ProductId, out var product) || !product.IsActive)
            {
                throw new DomainValidationException($"lines[{i}].productId", "Select a valid, active product.");
            }
            var unit = RequireUnit(units, li.ProductUnitId, product.Id, $"lines[{i}].productUnitId");
            if (li.Quantity <= 0) throw new DomainValidationException($"lines[{i}].quantity", "Quantity must be greater than zero.");
            var baseQty = ConvertEntered(unit, product, li.Quantity, $"lines[{i}].quantity");

            lines.Add(new StockTransferLine
            {
                Id = Guid.NewGuid(),
                TransferId = transferId,
                LineNo = i + 1,
                ProductId = product.Id,
                // Print snapshots (PD-D27, CGST Rule 55): what the product was called and which HSN it carried when the request was made.
                ProductName = product.Name,
                HsnCode = !string.IsNullOrEmpty(product.HsnCode) ? product.HsnCode
                    : product.SubcategoryId is { } subcategoryId && subcategoryHsn.TryGetValue(subcategoryId, out var subHsn) ? subHsn : null,
                ProductUnitId = unit.Id,
                UnitId = unit.UnitId,
                UnitCode = unit.Unit.ShortCode,
                ConversionFactorToBase = unit.ConversionFactorToBase,
                RequestedQty = li.Quantity,
                RequestedBaseQty = baseQty,
            });
        }
        return lines;
    }

    /// <summary>HSN of the subcategories of products that carry none of their own: the fallback the tax resolver applies (product, then subcategory).</summary>
    private async Task<Dictionary<Guid, string>> LoadSubcategoryHsnAsync(IEnumerable<Product> products, CancellationToken ct)
    {
        var ids = products.Where(p => string.IsNullOrEmpty(p.HsnCode) && p.SubcategoryId != null).Select(p => p.SubcategoryId!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.ProductSubcategories.AsNoTracking().Where(sc => ids.Contains(sc.Id) && sc.HsnCode != null && sc.HsnCode != "").ToDictionaryAsync(sc => sc.Id, sc => sc.HsnCode!, ct);
    }

    internal static StockMovement Movement(
        Guid userId, StockTransfer transfer, StockTransferLine line, StockMovementType type, Guid locationId, Guid batchId, decimal signedQty,
        Guid productUnitId, string unitCode, decimal factor, decimal? enteredQty, AdjustmentType? reason) =>
        MovementSnapshot.Apply(new StockMovement
        {
            Id = Guid.NewGuid(),
            ProductId = line.ProductId,
            StockLocationId = locationId,
            PurchaseBatchId = batchId,
            Type = type,
            QuantityBaseUnits = signedQty,
            ReferenceType = "StockTransfer",
            ReferenceId = transfer.Id,
            ReferenceNo = transfer.TransferNo,
            UserId = userId,
            Notes = reason?.ToString(),
            ReasonCode = reason,
        }, productUnitId, unitCode, factor, enteredQty);

    private void Audit(Guid userId, string? correlationId, string action, StockTransfer transfer, StockTransferStatus? before, object after, string? reason = null) =>
        AuditLog.Append(db, userId, correlationId, action, AuditTargets.StockTransfer, transfer.Id, reason,
            before is null ? null : new { status = before.ToString() }, after);

    private static object Snapshot(StockTransfer t, StockTransferStatus? statusOverride = null, Guid? receiptId = null) => new
    {
        transferNo = t.TransferNo,
        status = (statusOverride ?? t.Status).ToString(),
        sourceLocationId = t.SourceLocationId,
        destinationLocationId = t.DestinationLocationId,
        receiptId,
    };
}
