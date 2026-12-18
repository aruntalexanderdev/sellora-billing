using Sellora.Domain.Entities;
using Sellora.Domain.Pricing;
using Sellora.Domain.Purchasing;

namespace Sellora.Domain.Abstractions;

/// <summary>R3c: late landed cost on a received purchase (docs/features/r3c-margin-tools.md, "Late charge"). Value only: base currency, no tax, no payable.
/// Throws <see cref="DomainValidationException"/> (fields <c>charges[i].amount</c>, <c>charges[i].chargeTypeId</c>, <c>adjustmentDate</c>, <c>reason</c>, <c>Status</c>, <c>idempotencyKey</c>).</summary>
public interface IPurchaseCostAdjustmentService
{
    /// <summary>What a late charge would do, per line and batch. Writes nothing and takes no lock. Null when the purchase does not exist.</summary>
    Task<CostAdjustmentPreview?> PreviewAsync(Guid purchaseOrderId, CostAdjustmentInput input, CancellationToken ct = default);

    /// <summary>Posts the document: allocates, re-costs the remaining stock of the batches, writes lines, charges and cost variances. Null when the purchase does not exist.</summary>
    Task<PurchaseCostAdjustment?> CreateAsync(Guid purchaseOrderId, CostAdjustmentInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Reverses a posted charge document (once): takes its increment off whatever stock remains. Null when the document does not exist.</summary>
    Task<PurchaseCostAdjustment?> ReverseAsync(Guid adjustmentId, string? reason, Guid userId, CancellationToken ct = default);
}

/// <summary>R3c: markup rules (company level). Writes need company-level Inventory.Price and an all-branch member (R3b-DQ1); otherwise <see cref="PriceAccessForbiddenException"/>.</summary>
public interface IMarkupRuleService
{
    Task<MarkupRule> CreateAsync(MarkupRuleInput input, Guid userId, CancellationToken ct = default);

    /// <summary>The key (category, subcategory, level) cannot change. Null when the rule does not exist.</summary>
    Task<MarkupRule?> UpdateAsync(Guid id, MarkupRuleInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Deactivates; false when the rule does not exist.</summary>
    Task<bool> DeactivateAsync(Guid id, Guid userId, CancellationToken ct = default);
}

/// <summary>R3c: bulk price runs. Preview saves the run and its lines (prices are not written); apply writes through <see cref="IPricingService.ApplyBulkAsync"/>.</summary>
public interface IBulkPriceService
{
    /// <summary>Evaluates the filter and stores the run. Throws <see cref="DomainValidationException"/> (<c>filters</c> over 5,000 units, <c>percent</c>, <c>reason</c>, <c>level</c>, <c>branchId</c>)
    /// and <see cref="PriceAccessForbiddenException"/> when the caller may not price the run's scope.</summary>
    Task<PriceChangeBatch> PreviewAsync(BulkPreviewInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Applies the run (creator only; scope rechecked). An applied run returns its stored result; a half-applied one resumes. Null when the run does not exist or is not the caller's.
    /// An expired run is refused with a <c>batchId</c> error.</summary>
    Task<BulkApplyResult?> ApplyAsync(Guid batchId, bool acknowledgeBelowCost, Guid userId, CancellationToken ct = default);
}

/// <summary>R3c-DQ10: the company's purchase charge types. The system type <c>Other</c> is fixed (no change, never inactive). A code is unique per company (case-insensitive) and cannot change after creation.</summary>
public interface IPurchaseChargeTypeService
{
    Task<PurchaseChargeType> CreateAsync(string code, string name, short sortOrder, CancellationToken ct = default);

    /// <summary>Null when the type does not exist.</summary>
    Task<PurchaseChargeType?> UpdateAsync(Guid id, string code, string name, bool isActive, short sortOrder, CancellationToken ct = default);
}
