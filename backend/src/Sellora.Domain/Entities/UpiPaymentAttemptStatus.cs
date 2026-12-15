namespace Sellora.Domain.Entities;

public enum UpiPaymentAttemptStatus
{
    Pending,
    Confirmed,
    Expired,
    Cancelled,

    /// <summary>Gateway attempts only (PG-D21): final expiry check kept failing; ClosedAt stays null so a new QR is allowed.</summary>
    NeedsReview,
}
