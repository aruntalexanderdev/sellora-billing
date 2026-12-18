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

    /// <summary>Trusted-caller overload: the company Retail price, no permission check (seeding, tests). Controllers use the checked overload.</summary>
    Task<SellingPrice> SetPriceAsync(Guid productUnitId, decimal price, Guid userId, CancellationToken ct = default);

    /// <summary>Closes the open price of the key without opening a new one (R3b-DQ5). Idempotent: nothing open = nothing to do. The company Retail price cannot be cleared
    /// ("level" error). Same permission and branch rules as <see cref="SetPriceAsync(Guid, decimal, PriceLevel, Guid?, Guid, CancellationToken)"/>.</summary>
    Task ClearPriceAsync(Guid productUnitId, PriceLevel level, Guid? branchId, Guid userId, CancellationToken ct = default);
}

/// <summary>The caller can use the branch but does not hold the price permission there (company prices: not company-wide). The API answers 403.</summary>
public sealed class PriceAccessForbiddenException(string message) : Exception(message);
