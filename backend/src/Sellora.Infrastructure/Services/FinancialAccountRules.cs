using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

internal static class FinancialAccountRules
{
    /// <summary>A payment or expense may name an account, but only one that exists and is active.
    /// Null means the money is not tracked against an account. An account tagged with a branch may only be used for documents of
    /// that branch, by a member who may access that branch. FI-D59 applies FI-D22 to payments: a company-level account may only be used
    /// by a member covering every branch; for them it is usable for any document. A document without a branch (company-level expense)
    /// may use any account the member may access.</summary>
    public static async Task EnsureUsableAsync(SelloraDbContext db, Guid? accountId, Guid? branchId, CancellationToken ct)
    {
        if (accountId is null) return;
        await LoadUsableAsync(db, accountId.Value, branchId, ct);
    }

    /// <summary>The same checks as <see cref="EnsureUsableAsync"/>, returning the account.</summary>
    public static async Task<FinancialAccount> LoadUsableAsync(SelloraDbContext db, Guid accountId, Guid? branchId, CancellationToken ct)
    {
        var account = await db.FinancialAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct)
            ?? throw new DomainValidationException("AccountId", "Select a valid account.");
        if (!account.IsActive)
        {
            throw new DomainValidationException("AccountId", $"{account.Name} is inactive.");
        }
        if (account.BranchId is null)
        {
            if (!CanUseCompanyLevelAccounts(db))
            {
                throw new DomainValidationException("AccountId", $"{account.Name} is a company-level account; only members covering every branch can use it.");
            }
            return account;
        }
        if (!db.BranchContext.CanAccess(account.BranchId.Value) || (branchId is { } documentBranch && account.BranchId != documentBranch))
        {
            throw new DomainValidationException("AccountId", $"{account.Name} belongs to another branch.");
        }
        return account;
    }

    /// <summary>UPI-D14 / CB-D2 / CB-D4: a UPI, card or bank transfer payment goes into a usable account of kind Bank (400 <c>AccountId</c>
    /// otherwise; none given is also refused). <paramref name="requireVpa"/>: the UPI QR flow also needs a VPA on the account.</summary>
    public static async Task<FinancialAccount> LoadBankAccountAsync(
        SelloraDbContext db, PaymentMethod method, Guid? accountId, Guid? branchId, bool requireVpa, CancellationToken ct)
    {
        var label = MethodLabel(method);
        if (accountId is null)
        {
            throw new DomainValidationException("AccountId", method == PaymentMethod.Upi
                ? "Select the bank account that received the UPI payment."
                : $"Select the bank account that received the {label} payment.");
        }
        var account = await LoadUsableAsync(db, accountId.Value, branchId, ct);
        if (account.Kind != FinancialAccountKind.Bank)
        {
            throw new DomainValidationException("AccountId", $"{account.Name} is not a bank account; {label} payments go into a bank account.");
        }
        if (requireVpa && account.UpiVpa is null)
        {
            throw new DomainValidationException("AccountId", $"No UPI VPA is set up on {account.Name}.");
        }
        return account;
    }

    /// <summary>UPI-D14: <see cref="LoadBankAccountAsync"/> for UPI payments.</summary>
    public static Task<FinancialAccount> LoadUpiAccountAsync(SelloraDbContext db, Guid? accountId, Guid? branchId, bool requireVpa, CancellationToken ct) =>
        LoadBankAccountAsync(db, PaymentMethod.Upi, accountId, branchId, requireVpa, ct);

    /// <summary>The methods that settle through a bank account and carry proof of payment: UPI, card, bank transfer.</summary>
    public static bool RequiresBankAccount(PaymentMethod method) =>
        method is PaymentMethod.Upi or PaymentMethod.Card or PaymentMethod.BankTransfer;

    public static string MethodLabel(PaymentMethod method) => method switch
    {
        PaymentMethod.Upi => "UPI",
        PaymentMethod.Card => "card",
        PaymentMethod.BankTransfer => "bank transfer",
        _ => method.ToString(),
    };

    /// <summary>UPI-D27 / CB: a refund paid by UPI, card or bank transfer leaves from a usable Bank account (400 <c>AccountId</c> when none is
    /// named or it is not a Bank); other methods keep the plain usable-account check.</summary>
    public static async Task EnsureRefundAccountAsync(SelloraDbContext db, PaymentMethod method, Guid? accountId, Guid? branchId, CancellationToken ct)
    {
        if (RequiresBankAccount(method))
        {
            var label = MethodLabel(method);
            if (accountId is null)
            {
                throw new DomainValidationException("AccountId", $"Select the bank account the {label} refund is paid from.");
            }
            var account = await LoadUsableAsync(db, accountId.Value, branchId, ct);
            if (account.Kind != FinancialAccountKind.Bank)
            {
                throw new DomainValidationException("AccountId", $"{account.Name} is not a bank account; {label} refunds are paid from a bank account.");
            }
            return;
        }
        await EnsureUsableAsync(db, accountId, branchId, ct);
    }

    /// <summary>FI-D22/FI-D59: company-level (shared) accounts are paid from or into only by members whose membership covers every branch.</summary>
    public static bool CanUseCompanyLevelAccounts(SelloraDbContext db) => db.BranchContext.AllowedBranchIds is null;

    /// <summary>
    /// FI-D59 (amends FI-D20): document payments may not take an account below its floor either. Looks at the financial
    /// transactions this unit of work is about to save (new rows, and rows whose status changes), nets their effect per account,
    /// and for every account that would lose money takes the account row lock (id order, after any document/stock locks) and
    /// checks the ledger balance against <c>-OverdraftLimit</c> (cash: zero). Call it inside the operation's transaction, right
    /// before <c>SaveChanges</c>. An operation that only brings money in is never refused, even on an overdrawn account.
    /// </summary>
    public static async Task EnsurePendingDebitsWithinLimitsAsync(SelloraDbContext db, string field, CancellationToken ct)
    {
        var net = new Dictionary<Guid, decimal>();
        foreach (var entry in db.ChangeTracker.Entries<FinancialTransaction>())
        {
            if (entry.Entity.AccountId is not { } accountId) continue;
            var effect = entry.State switch
            {
                EntityState.Added => Effect(entry.Entity.Direction, entry.Entity.Status, entry.Entity.BaseAmount),
                EntityState.Modified => Effect(entry.Entity.Direction, entry.Entity.Status, entry.Entity.BaseAmount)
                    - Effect(entry.Property(t => t.Direction).OriginalValue, entry.Property(t => t.Status).OriginalValue, entry.Property(t => t.BaseAmount).OriginalValue),
                _ => 0m,
            };
            if (effect != 0m) net[accountId] = net.GetValueOrDefault(accountId) + effect;
        }

        var debited = net.Where(n => n.Value < 0m).Select(n => n.Key).ToList();
        if (debited.Count == 0) return;

        await StockLocks.LockFinancialAccountsAsync(db, debited, ct);
        // Integrity read: the account a reversal goes back through may since have become hidden by the branch filter.
        var accounts = await db.FinancialAccounts.IgnoreQueryFilters([BranchQueryFilter.Name])
            .Where(a => debited.Contains(a.Id)).ToListAsync(ct);
        foreach (var account in accounts.OrderBy(a => a.Id))
        {
            EnsureWithinOverdraft(account, await BalanceAsync(db, account.Id, ct), -net[account.Id], field, showBalance: false);
        }
    }

    /// <summary>Balances are derived from the ledger, never stored: active money in less money out, in the base currency.
    /// Reads saved rows only.</summary>
    public static async Task<decimal> BalanceAsync(SelloraDbContext db, Guid accountId, CancellationToken ct) =>
        await db.FinancialTransactions.Where(t => t.AccountId == accountId && t.Status == FinancialTransactionStatus.Active)
            .SumAsync(t => (decimal?)(t.Direction == MoneyDirection.In ? t.BaseAmount : -t.BaseAmount), ct) ?? 0m;

    /// <summary>FI-D20/FI-D59: an account may not go below <c>-OverdraftLimit</c> (cash: below zero). <paramref name="showBalance"/> names the
    /// current balance in the message; document payments pass false, because a cashier may pay through an account whose balance they may not
    /// view (FI-D12, CashBank.View) - the payment pickers already show it to those who may.</summary>
    public static void EnsureWithinOverdraft(FinancialAccount account, decimal balance, decimal debit, string field, bool showBalance)
    {
        var limit = account.Kind == FinancialAccountKind.Cash ? 0m : account.OverdraftLimit;
        if (balance - debit >= -limit) return;

        var balanceText = showBalance ? $" (balance {StockQuantity.Format(balance)})" : "";
        throw new DomainValidationException(field, limit == 0m
            ? $"Insufficient balance: this would take {account.Name} below zero{balanceText}."
            : $"Insufficient balance: this would take {account.Name} below its overdraft limit of {StockQuantity.Format(limit)}{balanceText}.");
    }

    private static decimal Effect(MoneyDirection direction, FinancialTransactionStatus status, decimal baseAmount) =>
        status != FinancialTransactionStatus.Active ? 0m : direction == MoneyDirection.In ? baseAmount : -baseAmount;
}
