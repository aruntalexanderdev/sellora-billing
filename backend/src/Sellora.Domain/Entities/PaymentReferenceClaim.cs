using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// Claims a payment reference (UPI UTR) for one company so it cannot be used twice among active payments (UPI-D3, D13).
/// Reversing the payment stamps <see cref="ReleasedAt"/>, which frees the reference (partial unique index). Generic over
/// <see cref="PaymentMethod"/> so bank-transfer references can reuse it.
/// </summary>
public class PaymentReferenceClaim : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }

    public PaymentMethod PaymentMethod { get; set; }
    public required string Reference { get; set; }

    /// <summary>Owner of the claim: exactly one of SalesPaymentId / GatewayPaymentId is set (DB CHECK).</summary>
    public Guid? SalesPaymentId { get; set; }

    /// <summary>A gateway UTR is claimed by the GatewayPayment, so excess money still blocks the same UTR being typed by hand.</summary>
    public Guid? GatewayPaymentId { get; set; }

    public DateTimeOffset? ReleasedAt { get; set; }

    /// <summary>The reversal entry that released the claim.</summary>
    public Guid? ReleasedBySalesPaymentId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
