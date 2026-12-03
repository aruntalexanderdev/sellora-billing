using Sellora.Domain.Entities;

namespace Sellora.Domain.Payments;

/// <summary>A new UPI QR for part or all of a sale's due amount. <see cref="ExpectedDue"/> is the due the cashier saw (optional).</summary>
public sealed record CreateUpiAttemptInput(Guid AccountId, decimal Amount, decimal? ExpectedDue = null, string? IdempotencyKey = null);

/// <summary>The cashier's confirmation of a Pending attempt with the bank's UTR (12 digits).</summary>
public sealed record ConfirmUpiAttemptInput(string? Utr, string? IdempotencyKey = null);
