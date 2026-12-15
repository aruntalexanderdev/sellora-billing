using Sellora.Domain.Entities;

namespace Sellora.Domain.Payments;

/// <summary>A refund to be recorded together with a return. <see cref="Amount"/> is in the currency of the
/// document being refunded (the sale's base currency, or the purchase's own currency).</summary>
/// <param name="Reference">Optional free-text reference (UPI-D10, sales refunds only); not unique.</param>
public sealed record RefundDetails(decimal Amount, PaymentMethod PaymentMethod, Guid? AccountId = null, string? Reason = null, string? Reference = null)
{
    /// <summary>PG-D26: refund the return through this gateway payment. The local refund entry is written when the gateway accepts it (after the return commits), not with the return.</summary>
    public Guid? GatewayPaymentId { get; init; }
}

/// <summary>Undoes one earlier payment that was entered in error.</summary>
public sealed record ReversePaymentInput(string? Reason)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}
