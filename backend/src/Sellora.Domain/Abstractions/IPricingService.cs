using Sellora.Domain.Entities;

namespace Sellora.Domain.Abstractions;

public interface IPricingService
{
    /// <summary>Closes the currently-open price of this (unit, level, branch) key (if any) and opens a new one (R3b: <paramref name="branchId"/> null = the company price).
    /// The unit must be active. Runs under the product's row lock so it serialises with product-unit edits, with sales and with concurrent price
    /// changes for the same product. Company prices need company-level Inventory.Price (R3b-DQ1); a branch price needs Inventory.Price at that branch, and the branch must be
    /// active and accessible ("branchId" error). Throws <see cref="DomainValidationException"/> for business-rule violations and <see cref="PriceAccessForbiddenException"/>
    /// when the caller may use the branch but lacks the permission there.</summary>
    Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, Guid userId, CancellationToken ct = default);

    /// <summary>R3c-DQ8: as above, labelled with how the change was made (<see cref="PriceChangeSource.Manual"/> or <see cref="PriceChangeSource.Rule"/>); Bulk is rejected ("source" error).</summary>
    Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, PriceLevel level, Guid? branchId, PriceChangeSource source, Guid userId, CancellationToken ct = default);

    /// <summary>R3c: applies the pending lines of one product of a saved bulk run (<see cref="PriceChangeBatch"/>) in one transaction under the product's FOR UPDATE lock.
    /// Each pending line is re-checked: stale (today's own price differs from the previewed old price), MRP lowered since the preview, below cost without the acknowledgement.
    /// Otherwise the open price is closed and a new one opened (ChangeSource Bulk, the run id) with a <c>selling_price.changed</c> audit event. A failure rolls the product back
    /// and marks its pending lines Failed. Returns the outcome per line status; lines that are no longer pending are untouched (idempotent).</summary>
    Task<BulkProductResult> ApplyBulkAsync(Guid batchId, Guid productId, bool acknowledgeBelowCost, Guid userId, CancellationToken ct = default);

    /// <summary>Trusted-caller overload: the company Retail price, no permission check (seeding, tests). Controllers use the checked overload.</summary>
    Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, Guid userId, CancellationToken ct = default);

    /// <summary>Closes the open price of the key without opening a new one (R3b-DQ5). Idempotent: nothing open = nothing to do. The company Retail price cannot be cleared
    /// ("level" error). Same permission and branch rules as <see cref="SetPriceAsync(Guid, decimal, PriceLevel, Guid?, Guid, CancellationToken)"/>.</summary>
    Task ClearPriceAsync(Guid productUnitId, PriceLevel level, Guid? branchId, Guid userId, CancellationToken ct = default);
}

/// <summary>R3c: outcome of a bulk run apply. <see cref="Failed"/> lists the units that failed (<see cref="BulkFailure.Reason"/> is a message).</summary>
public sealed record BulkApplyResult(int Applied, int Stale, int Unchanged, int Skipped, IReadOnlyList<BulkFailure> Failed);

/// <summary>Per-product outcome of <see cref="IPricingService.ApplyBulkAsync"/>: units written, found stale or skipped, and (on a rolled-back product) the failures.</summary>
public sealed record BulkProductResult(int Applied, int Stale, int Skipped, IReadOnlyList<BulkFailure> Failed);

public sealed record BulkFailure(Guid ProductUnitId, string Message);

/// <summary>The caller can use the branch but does not hold the price permission there (company prices: not company-wide). The API answers 403.</summary>
public sealed class PriceAccessForbiddenException(string message) : Exception(message);
