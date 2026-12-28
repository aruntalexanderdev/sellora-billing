namespace Sellora.Domain.Entities;

public class SalesInvoiceLine
{
    public Guid Id { get; set; }

    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice SalesInvoice { get; set; } = null!;

    public Guid ProductId { get; set; }
    public Product Product { get; set; } = null!;

    /// <summary>Snapshot of <see cref="Product.Name"/> at sale time (PD-D27/PD-D29).</summary>
    public string? ProductName { get; set; }

    /// <summary>The product unit sold in at the till, e.g. "Loose kg".</summary>
    public Guid ProductUnitId { get; set; }
    public ProductUnit ProductUnit { get; set; } = null!;

    /// <summary>Snapshot of <see cref="ProductUnit.UnitId"/> at sale time. The FK is (ProductId, ProductUnitId) -> ProductUnits (ProductId, Id).</summary>
    public Guid UnitId { get; set; }
    public Unit Unit { get; set; } = null!;

    /// <summary>Snapshot of <c>Unit.ShortCode</c> at sale time.</summary>
    public string UnitCode { get; set; } = string.Empty;

    public decimal Qty { get; set; }

    /// <summary>Snapshot of the product unit's conversion factor at sale time — never recomputed later (docx §17).</summary>
    public decimal ConversionFactorToBase { get; set; }
    public decimal BaseQty { get; set; }

    /// <summary>Price per selling unit actually charged (the list price unless <see cref="PriceOverridden"/>).</summary>
    public decimal UnitPrice { get; set; }

    /// <summary>The open list price of the product unit at sale time. NULL only for legacy rows ("not recorded").</summary>
    public decimal? ListUnitPrice { get; set; }

    /// <summary>True when <see cref="UnitPrice"/> differs from <see cref="ListUnitPrice"/> by an authorised override (Sales.PriceOverride).</summary>
    public bool PriceOverridden { get; set; }

    /// <summary>R3a: MRP snapshot per sold unit (tax-inclusive); NULL when the item had no MRP.</summary>
    public decimal? Mrp { get; set; }

    /// <summary>R3a: tax-inclusive unit price after line discount that was compared with <see cref="Mrp"/>. Only set with an MRP.</summary>
    public decimal? MrpCheckUnitPrice { get; set; }

    /// <summary>R3a: true when the checked price exceeded the MRP and was saved with an override reason.</summary>
    public bool AboveMrp { get; set; }

    /// <summary>R3a: reason given for selling above MRP (max 200); set only when <see cref="AboveMrp"/>.</summary>
    public string? AboveMrpReason { get; set; }

    /// <summary>R3a: where <see cref="UnitPrice"/> came from; NULL on legacy rows.</summary>
    public SalesLinePriceSource? PriceSource { get; set; }

    /// <summary>R3b: the level whose list price was actually used (after fallback). NULL with <see cref="PriceScope"/> for MRP, manual and legacy lines.</summary>
    public PriceLevel? PriceLevel { get; set; }

    /// <summary>R3b: whether that list price was the company's or the branch's. NULL exactly when <see cref="PriceLevel"/> is NULL.</summary>
    public PriceScope? PriceScope { get; set; }

    public Guid TaxId { get; set; }
    public Tax Tax { get; set; } = null!;

    /// <summary>Snapshot of the tax rate at sale time.</summary>
    public decimal TaxRatePercent { get; set; }

    public decimal Discount { get; set; }

    /// <summary>Qty*UnitPrice - Discount, before tax.</summary>
    public decimal TaxableValue { get; set; }
    public decimal TaxAmount { get; set; }

    /// <summary>TaxableValue + TaxAmount.</summary>
    public decimal LineTotal { get; set; }

    /// <summary>Actual FIFO-consumed landed cost for this line — the real COGS basis (docx §12.5, §17).</summary>
    public decimal CostOfGoodsSold { get; set; }

    // ---- Tax snapshot (TP-4). History keeps NULL / the defaults (history lines were tax-exclusive). ----

    /// <summary>The sales profile and the exact dated version the line was calculated with (BR24). Simple FKs: lines carry no CompanyId; "version belongs to the profile
    /// and company" is a blocking V__tax-sales-snapshot.sql check. NULL on history until the TP-5 backfill.</summary>
    public Guid? TaxProfileId { get; set; }
    public Guid? TaxProfileVersionId { get; set; }

    /// <summary>Place of supply the line was calculated with; NULL on history.</summary>
    public PlaceOfSupply? PlaceOfSupply { get; set; }

    /// <summary>HSN/SAC snapshot (BR14), NULL when none.</summary>
    public string? HsnCode { get; set; }

    /// <summary>The line's <see cref="UnitPrice"/> included tax (the calculator's inclusive mode).</summary>
    public bool PriceIncludesTax { get; set; }

    /// <summary>Shares of the bill discount / bill charges allocated to this line.</summary>
    public decimal BillDiscountShare { get; set; }
    public decimal BillChargeShare { get; set; }

    // ---- R5a: snapshot of the line offer (BR23), and the line's share of the bill-value offer. <see cref="Discount"/> stays the manual discount. ----
    public Guid? OfferId { get; set; }
    public string? OfferName { get; set; }
    public OfferKind? OfferKind { get; set; }
    public decimal? OfferValue { get; set; }
    public decimal OfferDiscount { get; set; }
    public decimal BillOfferShare { get; set; }

    public ICollection<SalesInvoiceLineTax> Taxes { get; set; } = new List<SalesInvoiceLineTax>();

    public ICollection<SalesInvoiceLineBatchConsumption> BatchConsumptions { get; set; } = new List<SalesInvoiceLineBatchConsumption>();
}

/// <summary>R3a: origin of a sales line's unit price.</summary>
public enum SalesLinePriceSource { List, Mrp, Manual }
