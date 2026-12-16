using Sellora.Domain.Entities;
using Sellora.Domain.Stock;

namespace Sellora.Domain.Abstractions;

public interface IStockAdjustmentService
{
    /// <summary>Posts a stock adjustment: decreases consume existing batches oldest-first; increases
    /// create a new batch. Always writes a StockMovement and updates the product's StockItem in one
    /// transaction. Throws <see cref="DomainValidationException"/> for business-rule violations.</summary>
    Task<StockAdjustment> CreateAdjustmentAsync(CreateAdjustmentInput input, Guid userId, CancellationToken ct = default);

    /// <summary>R3a (OQ11): audited correction of a batch's MRP (null clears it). The MRP is given per <see cref="CorrectBatchMrpInput.ProductUnitId"/> and stored as
    /// entered with that unit's factor. Saved invoice lines keep their snapshot. Null = batch not found. Throws <see cref="DomainValidationException"/>.</summary>
    Task<PurchaseBatch?> CorrectBatchMrpAsync(Guid batchId, CorrectBatchMrpInput input, Guid userId, string? correlationId = null, CancellationToken ct = default);
}
