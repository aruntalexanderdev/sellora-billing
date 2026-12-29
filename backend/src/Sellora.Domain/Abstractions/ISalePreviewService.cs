using Sellora.Domain.Sales;

namespace Sellora.Domain.Abstractions;

/// <summary>Prices a cart with the same rules, batches and selling location as the save (R5a), without locks and without writing.
/// It prices the cart as entered: whether the caller may use these prices, and whether stock covers them, is decided by
/// <see cref="ISalesService.CreateSaleAsync"/>. Validation problems are <see cref="DomainValidationException"/>s keyed like the save's.</summary>
public interface ISalePreviewService
{
    Task<SalePreview> PreviewAsync(SalePreviewInput input, CancellationToken ct = default);
}
