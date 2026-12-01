using Sellora.Domain.Entities;
using Sellora.Domain.Stock;

namespace Sellora.Domain.Abstractions;

/// <summary>
/// Phase 05 (FI-D35/D36) destination-side receiving. <see cref="RecordAsync"/> verifies quantities (a Verified receipt, no stock moves);
/// <see cref="PostAsync"/> moves the ACCEPTED quantity Transit to the destination exactly once. Business-rule violations throw
/// <see cref="DomainValidationException"/>; a consignment/receipt that does not exist or is not visible to the destination caller yields null (404).
/// Returned receipts carry Lines.
/// </summary>
public interface IConsignmentReceivingService
{
    /// <summary>FI-D53: marks an InTransit consignment arrived at its destination (StockTransfers.Receive at the destination; otherwise null = 404).
    /// Idempotent by state: an arrived consignment is returned unchanged. Recording the first receipt stamps arrival too.</summary>
    Task<Consignment?> ArriveAsync(Guid consignmentId, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>FI-D57: crates / empties handed back to the driver at the destination (count, null clears); once dispatched; Receive at the destination, else null.</summary>
    Task<Consignment?> SetCratesBackAsync(Guid consignmentId, int? cratesBack, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>FI-D58: earmarks posted, still-open damaged / rejected quantity to go back on the van's return leg (opened if needed; must not have left).
    /// StockTransfers.Receive at the destination; otherwise null (404). No stock moves. Returns the send-back with Lines.</summary>
    Task<ConsignmentSendBack?> CreateSendBackAsync(Guid consignmentId, CreateSendBackInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>FI-D58: cancels a Planned send-back (destination's Receive); the quantity is open again. Idempotent by state.</summary>
    Task<ConsignmentSendBack?> CancelSendBackAsync(Guid sendBackId, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>FI-D58: the warehouse (shipment source, StockTransfers.Receive) counts an InTransit send-back: the counted quantity is booked Transit → source as a
    /// Return-to-source disposition; any shortfall stays an open discrepancy. Idempotent by key.</summary>
    Task<ConsignmentSendBack?> ReceiveSendBackAsync(Guid sendBackId, ReceiveSendBackInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);

    Task<ConsignmentReceipt?> RecordAsync(Guid consignmentId, RecordReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>Posting an already Posted receipt is a no-op that returns it (idempotent by state).</summary>
    Task<ConsignmentReceipt?> PostAsync(Guid consignmentId, Guid receiptId, PostReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>Phase 06 (FI-D39): approves (= posts) a PendingApproval receipt. Needs StockTransfers.ApproveReceipt at the destination; otherwise null (404). Idempotent by state.</summary>
    Task<ConsignmentReceipt?> ApproveAsync(Guid consignmentId, Guid receiptId, ApproveReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>Phase 06 (FI-D39): rejects an unposted receipt for correction and frees its quantities. Rejecting a rejected receipt is a no-op.</summary>
    Task<ConsignmentReceipt?> RejectAsync(Guid consignmentId, Guid receiptId, RejectReceiptInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);

    /// <summary>Phase 06 (FI-D40): resolves damaged / rejected / missing quantities of POSTED receipts (write-off, return to source, accept to destination). Company-level StockTransfers.Resolve. Returns the disposition with Lines.</summary>
    Task<ConsignmentDisposition?> DispositionAsync(Guid consignmentId, RecordDispositionInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);
}
