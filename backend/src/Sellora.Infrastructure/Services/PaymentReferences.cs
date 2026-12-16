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

    public const string ReferenceField = "Reference";
    public const string CardLast4Field = "CardLast4";
    public const string ReceivedOnField = "ReceivedOn";

    [GeneratedRegex("^[0-9]{12}$")]
    private static partial Regex UtrPattern();

    [GeneratedRegex("^[A-Z0-9]{6,22}$")]
    private static partial Regex BankUtrPattern();

    [GeneratedRegex("^[A-Z0-9]{4,12}$")]
    private static partial Regex CardReferencePattern();

    [GeneratedRegex("^[0-9]{4}$")]
    private static partial Regex CardLast4Pattern();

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

    /// <summary>CB-D4/CB-D11: a bank transfer UTR is 6 to 22 letters or digits, stored upper-case. Trimmed and upper-cased; separators
    /// (spaces, hyphens) are rejected, never stripped. 400 on <paramref name="field"/> otherwise.</summary>
    public static string NormalizeBankUtr(string? utr, string field = UtrField)
    {
        var value = utr?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(value))
        {
            throw new DomainValidationException(field, "Enter the UTR of the bank transfer.");
        }
        if (!BankUtrPattern().IsMatch(value))
        {
            throw new DomainValidationException(field, "The UTR must be 6 to 22 letters or digits, without spaces or hyphens.");
        }
        return value;
    }

    /// <summary>CB-D2/CB-D11: a card approval code or RRN is 4 to 12 letters or digits, stored upper-case; separators are rejected.</summary>
    public static string NormalizeCardReference(string? reference, string field = ReferenceField)
    {
        var value = reference?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(value))
        {
            throw new DomainValidationException(field, "Enter the approval code or RRN from the card slip.");
        }
        if (!CardReferencePattern().IsMatch(value))
        {
            throw new DomainValidationException(field, "The approval code or RRN must be 4 to 12 letters or digits, without spaces or hyphens.");
        }
        return value;
    }

    /// <summary>The optional last 4 digits of a card: exactly 4 digits (never more; the full number is not stored, CB-D2). Null when blank.</summary>
    public static string? NormalizeCardLast4(string? last4, string field = CardLast4Field)
    {
        var value = last4?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (!CardLast4Pattern().IsMatch(value))
        {
            throw new DomainValidationException(field, "Enter exactly the last 4 digits of the card.");
        }
        return value;
    }

    /// <summary>CB-D10: the optional date a bank transfer reached the account: not after tomorrow of the branch's business <paramref name="today"/> (#80; one day of grace, as before) and not before the invoice date.</summary>
    public static DateOnly? NormalizeReceivedOn(DateOnly? receivedOn, DateOnly invoiceDate, DateOnly today, string field = ReceivedOnField)
    {
        if (receivedOn is null) return null;
        if (receivedOn.Value > today.AddDays(1))
        {
            throw new DomainValidationException(field, "The received-on date cannot be in the future.");
        }
        if (receivedOn.Value < invoiceDate)
        {
            throw new DomainValidationException(field, "The received-on date cannot be before the invoice date.");
        }
        return receivedOn;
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
            throw DuplicateUtr(method);
        }
        db.PaymentReferenceClaims.Add(new PaymentReferenceClaim
        {
            Id = Guid.NewGuid(), PaymentMethod = method, Reference = reference, SalesPaymentId = payment.Id,
        });
    }

    /// <summary>Payment gateway: the reference a gateway payment may claim and carry on its sales payment row. A UPI reference must be a 12-digit UTR, a bank transfer
    /// 6 to 22 letters or digits (upper-cased); anything else (card, odd formats) is not claimable and stays only on the gateway payment (PG-D18).</summary>
    public static string? TryGatewayReference(PaymentMethod method, string? utr)
    {
        var value = utr?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(value)) return null;
        return method switch
        {
            PaymentMethod.Upi when UtrPattern().IsMatch(value) => value,
            PaymentMethod.BankTransfer when BankUtrPattern().IsMatch(value) => value,
            _ => null,
        };
    }

    /// <summary>Reversing a payment frees its UTR: stamps ReleasedAt and the reversal entry together.</summary>
    public static async Task ReleaseAsync(SelloraDbContext db, SalesPayment payment, SalesPayment reversal, CancellationToken ct)
    {
        var claim = await db.PaymentReferenceClaims.SingleOrDefaultAsync(c => c.SalesPaymentId == payment.Id && c.ReleasedAt == null, ct);
        if (claim is null) return;
        claim.ReleasedAt = reversal.CreatedAt; // same instant as the reversal entry (UPI-D28: both set, or neither)
        claim.ReleasedBySalesPaymentId = reversal.Id;
    }

    /// <summary>Payment gateway: the gateway payment (not a sales payment) holds the claim, so even money waiting as excess blocks the same UTR typed by hand. Call inside the
    /// operation's transaction after <see cref="LockAsync"/>.</summary>
    public static void ClaimForGateway(SelloraDbContext db, Guid gatewayPaymentId, PaymentMethod method, string reference) =>
        db.PaymentReferenceClaims.Add(new PaymentReferenceClaim { Id = Guid.NewGuid(), PaymentMethod = method, Reference = reference, GatewayPaymentId = gatewayPaymentId });

    /// <summary>The duplicate message names the method (field stays <c>Utr</c>).</summary>
    public static DomainValidationException DuplicateUtr(PaymentMethod method = PaymentMethod.Upi) =>
        new(UtrField, method == PaymentMethod.BankTransfer
            ? "This UTR is already used by another bank transfer payment."
            : "This UTR is already used by another UPI payment.");

    /// <summary>A unique violation of the active-claim index (a concurrent request won the race the advisory lock should prevent).</summary>
    public static bool IsDuplicateClaim(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ClaimUniqueIndex };

    /// <summary>SaveChanges that turns a duplicate-UTR unique violation into 400 <c>Utr</c> (the message names <paramref name="method"/>).</summary>
    public static async Task SaveAsync(SelloraDbContext db, CancellationToken ct, PaymentMethod method = PaymentMethod.Upi)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsDuplicateClaim(ex))
        {
            throw DuplicateUtr(method);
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
