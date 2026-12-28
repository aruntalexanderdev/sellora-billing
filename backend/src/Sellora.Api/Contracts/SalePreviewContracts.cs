using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

public record SalePreviewLineRequest(
    [Required] Guid? ProductId,
    [Required] Guid? ProductUnitId,
    [Range(0.001, 999999999)] decimal Qty,
    [Range(0, 999999999)] decimal UnitPrice,
    [Range(0, 999999999)] decimal Discount);

/// <summary>The cart of <see cref="CreateSaleRequest"/> without the payment. At most one of the bill discount percent and amount.</summary>
public record SalePreviewRequest(
    [Required] Guid? CustomerId,
    [Required] DateOnly? InvoiceDate,
    [Required, MinLength(1), MaxLength(200)] SalePreviewLineRequest[] Lines,
    Guid? StockLocationId = null,
    PriceLevel? PriceLevel = null,
    [Range(0, 100)] decimal? BillDiscountPercent = null,
    [Range(0, 999999999)] decimal? BillDiscountAmount = null,
    [Range(0, 999999999)] decimal BillCharges = 0m);

/// <summary><see cref="StockShort"/>: the location does not cover the line, so its batches (and MRP) are unknown and the save will refuse it.</summary>
public record SalePreviewLineDto(decimal Qty, decimal UnitPrice, decimal? Mrp, bool AboveMrp, bool StockShort);

/// <summary><see cref="Lines"/> runs parallel to <c>Tax.Lines</c>; <c>Tax.Lines[k].Index</c> is the cart line, and a cart line split by MRP has several.</summary>
public record SalePreviewDto(TaxDocumentPreviewDto Tax, IReadOnlyList<SalePreviewLineDto> Lines);
