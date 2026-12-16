using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// One row per provider payment (PG-D18 unique key). Its gross <see cref="Amount"/> splits into applied <see cref="SalesPayment"/>s,
/// unapplied excess (off-ledger until resolved, PG-D5/D14/D31) and refunds. Excess = Amount - AppliedAmount (gross booked; reversals count in RefundedAmount, PG-D46) - ExcessRefundedAmount.
/// </summary>
public class GatewayPayment : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public Guid ConnectionId { get; set; }

    /// <summary>The invoice the money was meant for.</summary>
    public Guid SalesInvoiceId { get; set; }
    public PaymentProvider Provider { get; set; }
    public required string ProviderPaymentId { get; set; }

    /// <summary>Exactly one of attempt / link is set (DB CHECK).</summary>
    public Guid? UpiPaymentAttemptId { get; set; }
    public Guid? PaymentLinkId { get; set; }

    /// <summary>Upi, Card or BankTransfer (net banking, PG-D36).</summary>
    public PaymentMethod Method { get; set; }
    public decimal Amount { get; set; }

    /// <summary>UTR/RRN as supplied by the gateway; no format check (PG-D18).</summary>
    public string? Utr { get; set; }
    public CardNetwork? CardNetwork { get; set; }
    public string? CardLast4 { get; set; }

    public decimal AppliedAmount { get; set; }
    public decimal ExcessRefundedAmount { get; set; }
    public decimal RefundedAmount { get; set; }
    public GatewayReviewStatus ReviewStatus { get; set; } = GatewayReviewStatus.None;

    /// <summary>Manual-fallback payment this gateway report was matched to on UTR (PG-D19).</summary>
    public Guid? MatchedSalesPaymentId { get; set; }

    public DateTimeOffset PaidAt { get; set; }
    public GatewayCapturedVia CapturedVia { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}
