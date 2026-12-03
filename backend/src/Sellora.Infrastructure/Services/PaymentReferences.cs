using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// UPI QR payments: the shared UTR rules (format, per-company uniqueness among active payments, release on reversal) and the
/// 2-decimal rule for payment amounts (UPI-D19). A UTR is claimed through <see cref="PaymentReferenceClaim"/>: an advisory lock on
/// (company, method, UTR) serialises the check, the partial unique index is the backstop.
/// </summary>
internal static partial class PaymentReferences
{
    public const string UtrField = "Utr";
    public const string ClaimUniqueIndex = "IX_PaymentReferenceClaims_Active";
    public const int RefundReferenceMaxLength = 50;

    [GeneratedRegex("^[0-9]{12}$")]
    private static partial Regex UtrPattern();

    /// <summary>Trims and checks a UTR: exactly 12 digits. 400 on <paramref name="field"/> otherwise.</summary>
    public static string NormalizeUtr(string? utr, string field = UtrField)
    {
        var value = utr?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            throw new DomainValidationException(field, "Enter the 12-digit UTR from the bank app or SMS.");
        }
        if (!UtrPattern().IsMatch(value))
        {
            throw new DomainValidationException(field, "The UTR must be exactly 12 digits.");
        }
        return value;
    }

    /// <summary>The optional free-text reference of a refund (UPI-D10): trimmed, at most 50 characters, not unique.</summary>
    public static string? NormalizeRefundReference(string? reference, string field = "Reference")
    {
        var value = reference?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > RefundReferenceMaxLength)
        {
            throw new DomainValidationException(field, $"The reference must be at most {RefundReferenceMaxLength} characters.");
        }
        return value;
    }

    /// <summary>Takes the transaction-scoped advisory lock for (company, method, reference) so two requests with the same UTR queue up.
    /// Must run inside the operation's transaction; takes no lock under the in-memory provider.</summary>
    public static async Task LockAsync(SelloraDbContext db, PaymentMethod method, string reference, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        var companyId = db.CompanyContext.RequireCompanyId();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({$"sellora:payref:{companyId}:{method}:{reference}"}))", ct);
    }

    /// <summary>Locks and checks the UTR (400 <c>Utr</c> when an active claim holds it), then adds the claim for <paramref name="payment"/>.</summary>
    public static async Task ClaimAsync(SelloraDbContext db, SalesPayment payment, PaymentMethod method, string reference, CancellationToken ct)
    {
        await LockAsync(db, method, reference, ct);
        if (await db.PaymentReferenceClaims.AnyAsync(c => c.PaymentMethod == method && c.Reference == reference && c.ReleasedAt == null, ct)
            || db.PaymentReferenceClaims.Local.Any(c => c.PaymentMethod == method && c.Reference == reference && c.ReleasedAt == null))
        {
            throw DuplicateUtr();
        }
        db.PaymentReferenceClaims.Add(new PaymentReferenceClaim
        {
            Id = Guid.NewGuid(), PaymentMethod = method, Reference = reference, SalesPaymentId = payment.Id,
        });
    }

    /// <summary>Reversing a payment frees its UTR: stamps ReleasedAt and the reversal entry together.</summary>
    public static async Task ReleaseAsync(SelloraDbContext db, SalesPayment payment, SalesPayment reversal, CancellationToken ct)
    {
        var claim = await db.PaymentReferenceClaims.SingleOrDefaultAsync(c => c.SalesPaymentId == payment.Id && c.ReleasedAt == null, ct);
        if (claim is null) return;
        claim.ReleasedAt = reversal.CreatedAt; // same instant as the reversal entry (UPI-D28: both set, or neither)
        claim.ReleasedBySalesPaymentId = reversal.Id;
    }

    public static DomainValidationException DuplicateUtr() =>
        new(UtrField, "This UTR is already used by another UPI payment.");

    /// <summary>A unique violation of the active-claim index (a concurrent request won the race the advisory lock should prevent).</summary>
    public static bool IsDuplicateClaim(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ClaimUniqueIndex };

    /// <summary>SaveChanges that turns a duplicate-UTR unique violation into 400 <c>Utr</c>.</summary>
    public static async Task SaveAsync(SelloraDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsDuplicateClaim(ex))
        {
            throw DuplicateUtr();
        }
    }

    /// <summary>UPI-D19: a payment amount has at most <paramref name="decimals"/> decimal places; never silently rounded.</summary>
    public static void EnsureAmountDecimals(decimal amount, string field, int decimals = 2)
    {
        if (Math.Round(amount, decimals, MidpointRounding.AwayFromZero) != amount)
        {
            throw new DomainValidationException(field, decimals == 0
                ? "The amount must be a whole number."
                : $"The amount can have at most {decimals} decimal places.");
        }
    }
}
