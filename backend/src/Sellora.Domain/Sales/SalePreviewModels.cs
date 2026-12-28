using Sellora.Domain.Entities;
using Sellora.Domain.Taxes;

namespace Sellora.Domain.Sales;

public sealed record SalePreviewLineInput(Guid ProductId, Guid ProductUnitId, decimal Qty, decimal UnitPrice, decimal Discount);

/// <summary>A cart to price before it is saved (R5a). The fields mean the same as in <see cref="CreateSaleInput"/>.</summary>
public sealed record SalePreviewInput(
    Guid CustomerId,
    DateOnly InvoiceDate,
    IReadOnlyList<SalePreviewLineInput> Lines,
    Guid? StockLocationId = null,
    PriceLevel? PriceLevel = null,
    decimal? BillDiscountPercent = null,
    decimal? BillDiscountAmount = null,
    decimal BillCharges = 0m);

/// <summary>One line as it would be saved. A cart line drawing batches with different MRPs is saved as several lines, so several can share an index.</summary>
public sealed record SalePreviewLine(decimal Qty, decimal UnitPrice, decimal? Mrp, bool AboveMrp, bool StockShort)
{
    /// <summary>R5a: the line's offer and this line's amount of it (inside the tax line's <c>LineDiscount</c>); null when none.</summary>
    public SalePreviewOffer? Offer { get; init; }
}

public sealed record SalePreviewOffer(Guid Id, string Name, OfferKind Kind, decimal Value, decimal Amount);

/// <summary>The nearest bill offer not reached yet: how much more the bill, tax included, needs.</summary>
public sealed record SalePreviewNextOffer(string Name, decimal MissingAmount);

/// <summary><paramref name="Lines"/> runs parallel to <c>Tax.Lines</c>, whose <c>Index</c> is the position of the cart line in the request.</summary>
public sealed record SalePreview(TaxDocumentPreview Tax, IReadOnlyList<SalePreviewLine> Lines)
{
    public SalePreviewOffer? BillOffer { get; init; }
    public SalePreviewNextOffer? NextBillOffer { get; init; }
}
