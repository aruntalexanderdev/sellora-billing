using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// A UPI QR shown for part or all of a sale's due amount (docs/features/upi-qr-payments.md). At most one Pending attempt per
/// invoice (partial unique index). Confirming it records a <see cref="SalesPayment"/>; the attempt points to the payment, not the
/// reverse. No BranchId: access goes through the branch-filtered invoice.
/// </summary>
public class UpiPaymentAttempt : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public Guid SalesInvoiceId { get; set; }
    public Guid AccountId { get; set; }

    public PaymentProvider Provider { get; set; } = PaymentProvider.Manual;
    public UpiPaymentAttemptStatus Status { get; set; } = UpiPaymentAttemptStatus.Pending;

    public decimal Amount { get; set; }

    /// <summary>Payee VPA and name as shown on the QR (snapshot of the account at creation). Required for Manual attempts (DB CHECK), null for gateway QRs.</summary>
    public string? PayeeVpa { get; set; }
    public string? PayeeName { get; set; }

    /// <summary>Created + 15 minutes (UPI-D7). Expiry is evaluated lazily (UPI-D9).</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public Guid? ConfirmedSalesPaymentId { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public Guid? ConfirmedByUserId { get; set; }

    /// <summary>Set when the attempt is Cancelled or Expired (DB CHECK).</summary>
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedByUserId { get; set; }

    // Gateway QR (payment-gateway feature): ConnectionId is set iff Provider <> Manual (DB CHECK).
    public Guid? ConnectionId { get; set; }
    public string? ProviderQrId { get; set; }
    public string? QrImageUrl { get; set; }

    /// <summary>UPI intent string if the gateway returned one (rendered client-side), else null.</summary>
    public string? QrPayload { get; set; }
    public DateTimeOffset? NextCheckAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public int CheckFailures { get; set; }
    public string? LastCheckError { get; set; }

    /// <summary>Set once the QR was closed at the gateway; the job retries closing Cancelled/Expired rows that have a ProviderQrId and no value here.</summary>
    public DateTimeOffset? GatewayClosedAt { get; set; }

    /// <summary>'Cashier','NewQr','Expired','GatewayError','SaleCancelled','FallbackToManual'.</summary>
    public string? CloseReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
}
