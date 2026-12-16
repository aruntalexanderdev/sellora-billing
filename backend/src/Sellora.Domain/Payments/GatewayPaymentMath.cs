using Sellora.Domain.Entities;

namespace Sellora.Domain.Payments;

/// <summary>The arithmetic of one gateway payment's money (docs/features/payment-gateway.md, Database design 5): what is booked, what waits for a decision, what can still be refunded.</summary>
public static class GatewayPaymentMath
{
    /// <summary>Excess = Amount - applied - excess-refunded - the part already covered by a matched manual payment (PG-D19).</summary>
    public static decimal Excess(GatewayPayment g, decimal matchedCovered = 0m) =>
        Math.Max(0m, g.Amount - g.AppliedAmount - g.ExcessRefundedAmount - matchedCovered);

    /// <summary>Refundable now: never more than was paid minus what was already (or is being) refunded (PG-D17).</summary>
    public static decimal Refundable(GatewayPayment g) => Math.Max(0m, g.Amount - g.RefundedAmount);
}
