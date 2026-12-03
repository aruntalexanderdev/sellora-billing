using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Accounts;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.TestData;

/// <summary>A clock a test moves by hand (UPI-D7: a QR is valid for 15 minutes).</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// The smallest database a UPI QR test needs, built through the real services where they exist: an INR company (settings row), a user, a Bank account
/// with a UPI VPA, a Cash account, and sales invoices (header only, no lines: payments need none) that owe money. Every helper opens its own context,
/// so what a test reads back has been committed.
/// </summary>
public sealed class UpiWorld
{
    public const string BankVpa = "store@okhdfc";
    public const string BankPayee = "Sellora Mart";
    public const string Utr1 = "400000000001", Utr2 = "400000000002", Utr3 = "400000000003";

    private static readonly DateOnly OpeningDate = new(2026, 1, 1);
    private int _invoices;

    private UpiWorld(Guid userId, Guid bankId, Guid cashId, Guid customerId)
    {
        UserId = userId;
        BankId = bankId;
        CashId = cashId;
        CustomerId = customerId;
    }

    public Guid UserId { get; }

    /// <summary>A Bank account with <see cref="BankVpa"/> (QR-capable).</summary>
    public Guid BankId { get; }

    public Guid CashId { get; }

    public Guid CustomerId { get; }

    public static async Task<UpiWorld> SeedAsync(TestDatabase database)
    {
        await using var db = database.CreateDbContext();
        var inr = await db.Currencies.SingleAsync(c => c.Code == "INR");
        var role = new Role { Id = Guid.NewGuid(), Name = "UPI Tester", IsSystem = false };
        var user = new User
        {
            Id = Guid.NewGuid(), FirstName = "Upi", LastName = "Tester", Username = "upi-tester",
            Email = "upi-tester@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role,
        };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        db.AddRange(role, user, customer);
        if (!await db.BusinessSettings.AnyAsync())
        {
            db.BusinessSettings.Add(new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id });
        }
        await db.SaveChangesAsync();

        var accounts = new FinancialAccountService(db);
        var bank = await accounts.CreateAsync(new CreateAccountInput("HDFC Current", FinancialAccountKind.Bank, null, 0m, OpeningDate)
        {
            UpiVpa = BankVpa, UpiPayeeName = BankPayee,
        }, user.Id);
        var cash = await accounts.CreateAsync(new CreateAccountInput("Shop till", FinancialAccountKind.Cash, null, 0m, OpeningDate), user.Id);
        return new UpiWorld(user.Id, bank.Id, cash.Id, customer.Id);
    }

    /// <summary>A completed sale of <paramref name="grandTotal"/> with nothing paid (header only).</summary>
    public async Task<Guid> AddInvoiceAsync(TestDatabase database, decimal grandTotal = 1000m)
    {
        await using var db = database.CreateDbContext();
        var invoice = new SalesInvoice
        {
            Id = Guid.NewGuid(), InvoiceNo = $"SAL-UPI-{Interlocked.Increment(ref _invoices):0000}", CustomerId = CustomerId, InvoiceDate = new DateOnly(2026, 11, 2),
            PaymentMethod = PaymentMethod.Cash, Subtotal = grandTotal, GrandTotal = grandTotal, Status = SalesStatus.Completed, CreatedByUserId = UserId,
            BranchId = DefaultTenant.BranchId, StockLocationId = DefaultTenant.MainStoreLocationId,
        };
        db.SalesInvoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice.Id;
    }

    public async Task<UpiPaymentAttempt> CreateAttemptAsync(TestDatabase database, Guid invoiceId, decimal amount, TimeProvider? clock = null)
    {
        await using var db = database.CreateDbContext();
        return (await new UpiPaymentService(db, clock).CreateAttemptAsync(invoiceId, new CreateUpiAttemptInput(BankId, amount), UserId))!;
    }

    public async Task ConfirmAsync(TestDatabase database, Guid invoiceId, Guid attemptId, string utr, TimeProvider? clock = null)
    {
        await using var db = database.CreateDbContext();
        await new UpiPaymentService(db, clock).ConfirmAttemptAsync(invoiceId, attemptId, new ConfirmUpiAttemptInput(utr), UserId);
    }

    /// <summary>Create + confirm: the sale's UPI payment of <paramref name="amount"/> carrying <paramref name="utr"/>; returns its payment id.</summary>
    public async Task<Guid> PayAsync(TestDatabase database, Guid invoiceId, decimal amount, string utr)
    {
        var attempt = await CreateAttemptAsync(database, invoiceId, amount);
        await ConfirmAsync(database, invoiceId, attempt.Id, utr);
        await using var db = database.CreateDbContext();
        return await db.SalesPayments.Where(p => p.SalesInvoiceId == invoiceId && p.Reference == utr && p.Kind == PaymentEntryKind.Payment).Select(p => p.Id).SingleAsync();
    }
}
