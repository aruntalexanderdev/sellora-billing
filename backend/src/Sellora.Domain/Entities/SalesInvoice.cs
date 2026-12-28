using System.ComponentModel.DataAnnotations.Schema;
using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// A sale is a business transaction, not a plain CRUD record (docx §11, §17): completing one
/// atomically writes its lines, consumes purchase batches FIFO for real COGS, writes a stock
/// movement per line, and decrements each product's StockItem — all in one DB transaction.
/// </summary>
public class SalesInvoice : ICompanyOwned
{
    public Guid CompanyId { get; set; }

    /// <summary>The branch that owns this document (Phase 2, same-company composite FK). Never taken from a client body.</summary>
    public Guid BranchId { get; set; }

    /// <summary>The one stock location this document moves stock at (receiving / source / issuing / restock / adjusted). Phase 8:
    /// legacy rows map to the company's default branch store; same-company composite FK to StockLocations. Never taken from a client body unchecked.</summary>
    public Guid StockLocationId { get; set; }

    public Guid Id { get; set; }
    public required string InvoiceNo { get; set; }

    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;

    // ---- Party snapshot (PD-D27/PD-D29): copied from the customer at save time; prints never read the live master. NULL only transiently (additive migration, backfilled). ----
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }
    public string? CustomerAddress { get; set; }
    public string? CustomerStateName { get; set; }
    public string? CustomerGstin { get; set; }

    public DateOnly InvoiceDate { get; set; }

    /// <summary>R3b: the price level the bill was made at. NULL on invoices from before R3b (no backfill); every new invoice sets it.</summary>
    public PriceLevel? PriceLevel { get; set; }

    /// <summary>The method of the most recent payment (each payment also records its own).</summary>
    public PaymentMethod PaymentMethod { get; set; }
    /// <summary>Net money held from the customer: payments received less refunds and reversals.</summary>
    public decimal PaidAmount { get; set; }

    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal GrandTotal { get; set; }

    // ---- Tax snapshot (TP-4, docs/features/tax-profiles.md). History rows keep the defaults / NULL; NULL TaxableTotal and PlaceOfSupply mean "legacy". ----

    /// <summary>The whole-bill discount percentage as entered (NULL when an amount, or nothing, was entered).</summary>
    public decimal? BillDiscountPercent { get; set; }

    /// <summary>Whole-bill discount and charges in the invoice currency (numeric(18,4)).</summary>
    public decimal BillDiscountAmount { get; set; }
    public decimal BillCharges { get; set; }

    // ---- R5a: snapshot of the bill-value offer (BR23). All NULL / 0 when none applied; later edits of the offer never change it. ----
    public Guid? BillOfferId { get; set; }
    public string? BillOfferName { get; set; }
    public OfferKind? BillOfferKind { get; set; }
    public decimal? BillOfferValue { get; set; }
    public decimal? BillOfferMinAmount { get; set; }

    /// <summary>Σ line <see cref="SalesInvoiceLine.BillOfferShare"/>. Separate from <see cref="BillDiscountAmount"/>, which stays the manual discount.</summary>
    public decimal BillOfferAmount { get; set; }

    /// <summary>Σ line taxable values, numeric(18,4). NULL on history (the DTO falls back to Subtotal - DiscountTotal).</summary>
    public decimal? TaxableTotal { get; set; }

    /// <summary>Place of supply (BR12) resolved when the sale was saved; NULL on history.</summary>
    public PlaceOfSupply? PlaceOfSupply { get; set; }

    /// <summary>The state the supply was placed in (for a sale: the buyer's state, else the seller's own) and the seller's own state, snapshotted; NULL when unknown.</summary>
    public Guid? PlaceOfSupplyStateId { get; set; }
    public Guid? SellerStateId { get; set; }

    public PartyTaxStatus PartyTaxStatus { get; set; } = PartyTaxStatus.Unspecified;

    /// <summary>Soft findings of the save that created this instance (GST line without HSN). Not stored: empty on a loaded invoice.</summary>
    [NotMapped]
    public IReadOnlyList<Sellora.Domain.Sales.SaleWarning> Warnings { get; set; } = [];

    public SalesStatus Status { get; set; } = SalesStatus.Completed;

    public Guid CreatedByUserId { get; set; }
    public User CreatedByUser { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByUserId { get; set; }

    public ICollection<SalesInvoiceLine> Lines { get; set; } = new List<SalesInvoiceLine>();

    /// <summary>The payment ledger. <see cref="PaidAmount"/> is the running total of these rows, maintained
    /// only by the sales service.</summary>
    public ICollection<SalesPayment> Payments { get; set; } = new List<SalesPayment>();

    /// <summary>The value of goods customers have returned (tax included). Maintained only by the sales service.</summary>
    public decimal ReturnedAmount { get; set; }

    public ICollection<SalesReturn> Returns { get; set; } = new List<SalesReturn>();

    /// <summary>What the customer actually owes for: the grand total less returned goods.</summary>
    public decimal NetTotal => GrandTotal - ReturnedAmount;

    /// <summary>Due amount is always derived, never stored independently (docx §17). A cancelled sale owes nothing.</summary>
    public decimal DueAmount => Status == SalesStatus.Cancelled ? 0 : Math.Max(0, NetTotal - PaidAmount);

    /// <summary>Money held from the customer beyond what they owe — paid more than the net total, or paid on a
    /// sale that was then cancelled — and so refundable to them.</summary>
    public decimal RefundableAmount => Math.Max(0, PaidAmount - (Status == SalesStatus.Cancelled ? 0 : NetTotal));

    public PaymentStatus PaymentStatus => NetTotal <= 0 || PaidAmount >= NetTotal
        ? PaymentStatus.Paid
        : PaidAmount <= 0 ? PaymentStatus.Due : PaymentStatus.PartiallyPaid;
}
