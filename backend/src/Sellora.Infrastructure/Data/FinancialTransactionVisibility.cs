using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data;

/// <summary>
/// Phase 5 (D6/D7) branch visibility of the financial transaction ledger, kept in one place so every read agrees.
/// A transaction is visible iff its source document is visible to the caller (purchase payment -> purchase order, sales payment ->
/// sales invoice, expense), or, when it has no source document (opening balance, transfer), its account is visible
/// (company-level accounts follow the account's Branch filter; without an account, only members of every branch). Visibility is resolved by id lookups against the branch-filtered roots —
/// never through navigation projections.
/// </summary>
public static class FinancialTransactionVisibility
{
    public static IQueryable<FinancialTransaction> VisibleTo(this IQueryable<FinancialTransaction> query, SelloraDbContext db)
    {
        // R1b (as D5): a transaction with neither a source document nor an account belongs to no branch, like a company-level account,
        // so only members of every branch see it; otherwise it would show in each branch's figures and in no-branch (zero) reads.
        var allBranchMember = db.BranchContext.AllowedBranchIds is null;
        return query.Where(t =>
            (t.PurchasePaymentId != null && db.PurchasePayments.Any(p => p.Id == t.PurchasePaymentId && db.PurchaseOrders.Any(o => o.Id == p.PurchaseOrderId)))
            || (t.SalesPaymentId != null && db.SalesPayments.Any(p => p.Id == t.SalesPaymentId && db.SalesInvoices.Any(i => i.Id == p.SalesInvoiceId)))
            || (t.ExpenseId != null && db.Expenses.Any(e => e.Id == t.ExpenseId))
            || (t.PurchasePaymentId == null && t.SalesPaymentId == null && t.ExpenseId == null
                && (t.AccountId == null ? allBranchMember : db.FinancialAccounts.Any(a => a.Id == t.AccountId))));
    }
}
