using Sellora.Domain.Entities;
using Sellora.Domain.Payments;

namespace Sellora.Domain.Abstractions;

/// <summary>UPI QR payment attempts of a sale (docs/features/upi-qr-payments.md). Reads (list, get) live in the controller.</summary>
public interface IUpiPaymentService
{
    /// <summary>Shows a new QR: closes the sale's previous Pending attempt (Expired if past its expiry, else Cancelled) and inserts a
    /// Pending one, in one transaction under the invoice lock. Returns null if the sale does not exist. Throws
    /// <see cref="DomainValidationException"/> (AccountId, Amount, ExpectedDue, Status).</summary>
    Task<UpiPaymentAttempt?> CreateAttemptAsync(Guid salesInvoiceId, CreateUpiAttemptInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Confirms a Pending attempt with the UTR: records the sale payment (method Upi, reference, provider, VPA snapshot), claims the
    /// UTR and marks the attempt Confirmed. Returns null if the sale or attempt does not exist. Throws
    /// <see cref="UpiAttemptConflictException"/> when the attempt is not Pending (or has expired; Expired is persisted first).</summary>
    Task<SalesInvoice?> ConfirmAttemptAsync(Guid salesInvoiceId, Guid attemptId, ConfirmUpiAttemptInput input, Guid userId, CancellationToken ct = default);

    /// <summary>Cancels a Pending attempt. Returns null if it does not exist; throws <see cref="UpiAttemptConflictException"/> when not Pending.</summary>
    Task<UpiPaymentAttempt?> CancelAttemptAsync(Guid salesInvoiceId, Guid attemptId, Guid userId, CancellationToken ct = default);
}

/// <summary>The attempt is no longer Pending (409).</summary>
public sealed class UpiAttemptConflictException(string message) : Exception(message);
