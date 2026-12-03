using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Entities;
using Sellora.Domain.Expenses;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Concurrency;

/// <summary>
/// FI-D59 — a document payment reads the account balance only after it holds the account row lock
/// (<c>FinancialAccountRules.EnsurePendingDebitsWithinLimitsAsync</c> → <c>StockLocks.LockFinancialAccountsAsync</c>).
/// A gate transaction locks the till and spends its money; the expense must be seen waiting on the
/// <c>FinancialAccounts … FOR UPDATE</c> and, once the gate commits, be refused against the new balance.
/// If the check read the balance before (or without) the lock, the expense would succeed and the till would go negative.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AccountBalanceRaceTests(PostgresFixture postgres)
{
    private const string AccountLock = """%FROM "FinancialAccounts"%FOR UPDATE%""";

    [Fact]
    public async Task Expense_WaitsOnTheAccountLock_AndIsRefusedOnceAConcurrentPaymentSpentTheMoney()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        Guid tillId, categoryId, currencyId, userId;
        await using (var db = database.CreateDbContext())
        {
            var currency = new Currency { Id = Guid.NewGuid(), Code = "XTS", Name = "Test Rupee", Symbol = "₹" };
            var role = new Role { Id = Guid.NewGuid(), Name = "Balance Race Admin", IsSystem = false };
            var user = new User
            {
                Id = Guid.NewGuid(), FirstName = "Race", LastName = "Tester", Username = "balance-race",
                Email = "balance-race@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role,
            };
            var category = new ExpenseCategory { Id = Guid.NewGuid(), Name = "Race Tea" };
            db.AddRange(currency, role, user, category, new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = currency.Id });
            await db.SaveChangesAsync();
            var till = await new FinancialAccountService(db).CreateAsync(
                new CreateAccountInput("Race till", FinancialAccountKind.Cash, null, 100m, new DateOnly(2026, 11, 1)), user.Id);
            (tillId, categoryId, currencyId, userId) = (till.Id, category.Id, currency.Id, user.Id);
        }

        await using var race = await LockRace.BeginAsync(database, async gate =>
        {
            await LockRace.LockRow("FinancialAccounts", "Id", tillId)(gate);
            gate.FinancialTransactions.Add(new FinancialTransaction
            {
                // A manual outflow (one transfer leg): CK_FinancialTransactions_Source forbids a payment-typed row without its document.
                Id = Guid.NewGuid(), Type = FinancialTransactionType.Transfer, Direction = MoneyDirection.Out, TransactionDate = new DateOnly(2026, 11, 1),
                AccountId = tillId, CurrencyId = currencyId, Amount = 100m, ExchangeRateToBase = 1m, BaseAmount = 100m, PaymentMethod = PaymentMethod.Cash, CreatedByUserId = userId,
            });
            await gate.SaveChangesAsync();
        });
        var expense = await race.StartAsync("expense", db => new ExpenseService(db, new ExchangeRateService(db)).CreateAsync(
            new CreateExpenseInput(categoryId, new DateOnly(2026, 11, 1), currencyId, 100m, PaymentMethod.Cash, null, null, tillId), userId));
        await race.WaitBlockedAsync(expense, AccountLock);

        var outcomes = await race.ReleaseAsync(commit: true);

        var refused = Assert.IsType<DomainValidationException>(Assert.Single(outcomes));
        Assert.Equal("AccountId", refused.Field);
        await using var check = database.CreateDbContext();
        Assert.Equal(0, await check.Expenses.CountAsync());
        Assert.Equal(0m, await LedgerBalanceAsync(check, tillId));
    }

    private static async Task<decimal> LedgerBalanceAsync(SelloraDbContext db, Guid accountId) =>
        (await db.FinancialTransactions.AsNoTracking().Where(t => t.AccountId == accountId && t.Status == FinancialTransactionStatus.Active).ToListAsync())
        .Sum(t => t.Direction == MoneyDirection.In ? t.BaseAmount : -t.BaseAmount);
}
