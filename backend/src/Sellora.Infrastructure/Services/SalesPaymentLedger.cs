using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>What a UPI, card or bank transfer payment entry carries beyond the common fields (UPI QR payments).</summary>
internal sealed record PaymentExtras(
    string? Reference = null, PaymentProvider? Provider = null, string? UpiVpa = null, string? UpiPayeeName = null,
    string? CardLast4 = null, CardNetwork? CardNetwork = null, DateOnly? ReceivedOn = null,
    // Payment gateway: the gateway payment this entry books, and the text copied to the money transaction when it differs from the reference (UTR, else provider payment id).
    Guid? GatewayPaymentId = null, string? SourceReference = null);

/// <summary>
/// The one place money is recorded against a sales invoice, shared by <see cref="SalesService"/> and <see cref="UpiPaymentService"/>:
/// appends a ledger row and moves the invoice's running paid total (up for a payment, down for a refund or reversal); an existing
/// entry is never touched. Every entry writes its own financial transaction.
/// </summary>
internal static class SalesPaymentLedger
{
    // FOR UPDATE serialises concurrent money operations on the same invoice, so the due or refundable amount they are checked
    // against cannot go stale between the read and the save. The in-memory test provider has neither transactions nor row locks.
    public static async Task<SalesInvoice?> LockInvoiceAsync(SelloraDbContext db, Guid salesInvoiceId, CancellationToken ct) =>
        db.Database.IsRelational()
            ? await db.SalesInvoices
                .FromSqlInterpolated($"SELECT * FROM \"SalesInvoices\" WHERE \"CompanyId\" = {db.CompanyContext.RequireCompanyId()} AND \"Id\" = {salesInvoiceId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
            : await db.SalesInvoices.SingleOrDefaultAsync(i => i.Id == salesInvoiceId, ct);

    public static async Task<SalesPayment> RecordEntryAsync(
        SelloraDbContext db, SalesInvoice invoice, PaymentEntryKind kind, decimal amount, PaymentMethod method, DateOnly date, Guid userId,
        Guid? accountId, string? reason, Guid? reversesPaymentId, Guid? salesReturnId, PaymentExtras? extras, CancellationToken ct)
    {
        invoice.PaidAmount += kind == PaymentEntryKind.Payment ? amount : -amount;
        if (kind == PaymentEntryKind.Payment) invoice.PaymentMethod = method;

        var payment = new SalesPayment
        {
            Id = Guid.NewGuid(),
            SalesInvoiceId = invoice.Id,
            Kind = kind,
            ReversesPaymentId = reversesPaymentId,
            SalesReturnId = salesReturnId,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            PaymentDate = date,
            Amount = amount,
            ExchangeRateToBase = 1m,
            BaseAmount = amount,
            PaymentMethod = method,
            Reference = extras?.Reference,
            Provider = extras?.Provider,
            UpiVpa = extras?.UpiVpa,
            UpiPayeeName = extras?.UpiPayeeName,
            CardLast4 = extras?.CardLast4,
            CardNetwork = extras?.CardNetwork,
            ReceivedOn = extras?.ReceivedOn,
            GatewayPaymentId = extras?.GatewayPaymentId,
            CreatedByUserId = userId,
        };
        invoice.Payments.Add(payment);
        db.SalesPayments.Add(payment);

        // Sales are billed in the base currency, so the money moved is in the base currency too.
        var baseCurrencyId = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyId;
        var transaction = FinancialTransaction.ForSalesPayment(payment, baseCurrencyId, accountId);
        // The UTR, card approval code (or refund reference) is also copied to the money transaction so statements and reconciliation can find it.
        if ((extras?.SourceReference ?? extras?.Reference) is { } reference) transaction.SourceReference = reference;
        db.FinancialTransactions.Add(transaction);
        return payment;
    }
}
