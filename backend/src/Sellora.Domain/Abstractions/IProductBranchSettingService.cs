using Sellora.Domain.Entities;

namespace Sellora.Domain.Abstractions;

public interface IProductBranchSettingService
{
    /// <summary>R3b: sets (or, with null, clears back to "use the product level") the reorder level of a product at one branch. 0 = no alert at that branch.
    /// The branch must be active and accessible ("branchId" error) and the caller needs Inventory.Edit there (else <see cref="ProductBranchSettingForbiddenException"/>).
    /// Runs under the product's FOR KEY SHARE lock. Returns null when the product does not exist.</summary>
    Task<ProductBranchSetting?> SetReorderLevelAsync(Guid productId, Guid branchId, decimal? reorderLevel, Guid userId, CancellationToken ct = default);
}

/// <summary>The caller can use the branch but does not hold Inventory.Edit there. The API answers 403.</summary>
public sealed class ProductBranchSettingForbiddenException(string message) : Exception(message);
