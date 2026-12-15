using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Expenses;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

public class ExpenseService(SelloraDbContext db, IExchangeRateService exchangeRateService, IBusinessClock? businessClock = null) : IExpenseService
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);

    public async Task<Expense> CreateAsync(CreateExpenseInput input, Guid createdByUserId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var category = await db.ExpenseCategories.SingleOrDefaultAsync(c => c.Id == input.CategoryId, ct)
            ?? throw new DomainValidationException("CategoryId", "Select a valid category.");
        if (!category.IsActive)
        {
            throw new DomainValidationException("CategoryId", "This category is inactive.");
        }

        var currency = await db.Currencies.SingleOrDefaultAsync(c => c.Id == input.CurrencyId, ct)
            ?? throw new DomainValidationException("CurrencyId", "Select a valid currency.");
        if (!currency.IsActive)
        {
            throw new DomainValidationException("CurrencyId", $"{currency.Code} is inactive.");
        }

        PaymentReferences.EnsureAmountDecimals(input.Amount, "Amount", currency.DecimalPrecision);
        var amount = input.Amount;
        if (amount <= 0)
        {
            throw new DomainValidationException("Amount", "Amount must be greater than zero.");
        }
        if (input.ExpenseDate > (await clock.TodayAsync(input.BranchId, ct)).AddDays(1)) // one day of grace, as before; based on the business date (#80)
        {
            throw new DomainValidationException("ExpenseDate", "Expense date cannot be in the future.");
        }

        // Optional explicit branch tag (never stamped from the header for all-branch members: company-level stays their default).
        // R1 (D5, owner decision 2026-12-15): a member limited to some branches cannot see company-level expenses, so their untagged expense is
        // tagged to their active branch instead; otherwise it would vanish from them right after saving.
        var branchId = input.BranchId ?? (db.BranchContext.AllowedBranchIds is not null ? db.BranchContext.ActiveBranchId : null);
        var branch = branchId is { } tag
            ? await BranchRules.EnsureCanUseAsync(db, tag, requireActive: true, "BranchId", ct)
            : null;
        await FinancialAccountRules.EnsureUsableAsync(db, input.AccountId, branch?.Id, ct);

        var rate = await exchangeRateService.ResolveRateToBaseAsync(currency.Id, input.ExpenseDate, ct);
        var basePrecision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;
        var baseAmount = rate == 1m ? amount : Math.Round(amount * rate, basePrecision, MidpointRounding.AwayFromZero);

        // The counter row lock (DocumentNumbers) serialises concurrent creates like every other document series.
        await using var transaction = await StockLocks.BeginAsync(db, ct);
        var expenseNo = await DocumentNumbers.NextNumberAsync(db, DocumentSeries.Expense, null, ct);

        var expense = new Expense
        {
            Id = Guid.NewGuid(),
            ExpenseNo = expenseNo,
            BranchId = branch?.Id,
            CategoryId = category.Id,
            ExpenseDate = input.ExpenseDate,
            CurrencyId = currency.Id,
            Amount = amount,
            ExchangeRateToBase = rate,
            BaseAmount = baseAmount,
            PaymentMethod = input.PaymentMethod,
            Reference = Clean(input.Reference),
            Notes = Clean(input.Notes),
            CreatedByUserId = createdByUserId,
        };

        db.Expenses.Add(expense);
        db.FinancialTransactions.Add(FinancialTransaction.ForExpense(expense, input.AccountId));
        await FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync(db, "AccountId", ct);
        AiAssistAudit.Append(db, createdByUserId, null, input.AiAssistedFields, AuditTargets.Expense, expense.Id, _ => expense.Notes);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return expense;
    }

    public async Task<Expense?> UpdateAsync(Guid expenseId, UpdateExpenseInput input, Guid userId, CancellationToken ct = default)
    {
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Notes);
        var expense = await db.Expenses.SingleOrDefaultAsync(e => e.Id == expenseId, ct);
        if (expense is null) return null;

        if (expense.Status == ExpenseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This expense is cancelled and cannot be edited.");
        }

        // A category the expense already uses stays valid even if it was deactivated since.
        var category = await db.ExpenseCategories.SingleOrDefaultAsync(c => c.Id == input.CategoryId, ct)
            ?? throw new DomainValidationException("CategoryId", "Select a valid category.");
        if (!category.IsActive && category.Id != expense.CategoryId)
        {
            throw new DomainValidationException("CategoryId", "This category is inactive.");
        }

        if (input.BranchId != expense.BranchId)
        {
            // R1 (D5): untagging would move the expense to company level, which a member limited to some branches cannot see.
            if (input.BranchId is null && db.BranchContext.AllowedBranchIds is not null)
            {
                throw new DomainValidationException("BranchId", "Select one of your branches.");
            }
            if (input.BranchId is { } newBranchId)
            {
                var branch = await BranchRules.EnsureCanUseAsync(db, newBranchId, requireActive: true, "BranchId", ct);
                var accountBranchId = await db.FinancialTransactions
                    .Where(t => t.ExpenseId == expense.Id && t.AccountId != null)
                    // Integrity read: a hidden-branch account must still block retagging (Company filter stays on).
                    .Join(db.FinancialAccounts.IgnoreQueryFilters([BranchQueryFilter.Name]), t => t.AccountId!.Value, a => a.Id, (t, a) => a.BranchId)
                    .FirstOrDefaultAsync(ct);
                if (accountBranchId is { } tagged && tagged != branch.Id)
                {
                    throw new DomainValidationException("BranchId", "This expense was paid from an account that belongs to another branch.");
                }
            }
            expense.BranchId = input.BranchId;
        }

        expense.CategoryId = category.Id;
        expense.Reference = Clean(input.Reference);
        expense.Notes = Clean(input.Notes);
        expense.UpdatedAt = DateTimeOffset.UtcNow;

        AiAssistAudit.Append(db, userId, null, input.AiAssistedFields, AuditTargets.Expense, expense.Id, _ => expense.Notes);
        await db.SaveChangesAsync(ct);
        return expense;
    }

    public async Task<Expense?> CancelAsync(Guid expenseId, string? reason, Guid cancelledByUserId, CancellationToken ct = default)
    {
        var expense = await db.Expenses.SingleOrDefaultAsync(e => e.Id == expenseId, ct);
        if (expense is null) return null;

        if (expense.Status == ExpenseStatus.Cancelled)
        {
            throw new DomainValidationException("Status", "This expense has already been cancelled.");
        }

        expense.Status = ExpenseStatus.Cancelled;
        expense.CancelledAt = DateTimeOffset.UtcNow;
        expense.CancelledByUserId = cancelledByUserId;
        expense.CancellationReason = Clean(reason);

        // The money-out record stays for history but no longer counts toward totals.
        var transaction = await db.FinancialTransactions.SingleOrDefaultAsync(t => t.ExpenseId == expense.Id, ct);
        if (transaction is not null) transaction.Status = FinancialTransactionStatus.Cancelled;

        await db.SaveChangesAsync(ct);
        return expense;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
