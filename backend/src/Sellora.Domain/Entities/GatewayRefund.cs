using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>A refund of a <see cref="GatewayPayment"/> through the gateway API (PG-D6, D17, D33). Only payments are referenced, so refund-of-refund is impossible.</summary>
public class GatewayRefund : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public Guid GatewayPaymentId { get; set; }
    public Guid SalesInvoiceId { get; set; }
    public Guid ConnectionId { get; set; }
    public GatewayRefundPurpose Purpose { get; set; }
    public decimal Amount { get; set; }
    public GatewayRefundStatus Status { get; set; } = GatewayRefundStatus.Requested;
    public string? ProviderRefundId { get; set; }

    /// <summary>Local Refund/Reversal ledger entry written on acceptance; null for Excess (PG-D31).</summary>
    public Guid? RefundSalesPaymentId { get; set; }
    public Guid? SalesReturnId { get; set; }

    public required string Reason { get; set; }

    /// <summary>Required for RecordedManually (PG-D17).</summary>
    public string? ManualNote { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }

    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public DateTimeOffset? NextCheckAt { get; set; }
    public int CheckFailures { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
}
