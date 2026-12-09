using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Domain.Expenses;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Ai;

/// <summary>
/// D7 audit marker on the 15-row save-path table: one <c>ai.assist_accepted</c> event per accepted field, in the document's own save,
/// never on a replay, a blank value or an absent marker, and a field the method does not allow is a 400 that saves nothing.
/// Data-driven over one <see cref="SavePath"/> per method; the stock-transfer / shipment / consignment paths are in <see cref="AiAssistedTransferShipmentTests"/>.
/// </summary>
public class AiAssistedSavePathTests
{
    private const string Text = "Customer Ravi said the 4 kg bag was torn";

    /// <summary>One save method under test. <c>Save</c> returns the id the event must target; <c>Snapshot</c> is the state a refused save must leave untouched.</summary>
    internal sealed record SavePath(
        string TargetType, string Field, string Disallowed, bool Replays,
        Func<IReadOnlyList<AiAssistedField>?, string?, string?, Task<Guid>> Save, Func<Task<string>> Snapshot, SelloraDbContext Db);

    private static readonly DateOnly D = new(2026, 9, 10);

    // ---------------------------------------------------------------- world (the returns fixture shape)

    private sealed record World(SelloraDbContext Db, PurchaseService Purchases, ISalesService Sales, FinancialAccountService Accounts, ExpenseService Expenses,
        Currency Inr, Supplier Supplier, Customer Customer, Product Product, ProductUnit Kg, Guid UserId);

    private static async Task<World> SeedAsync()
    {
        var db = TestCompany.NewDb(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var user = TestUsers.Admin();
        var unit = TestUnits.Kilogram();
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 0m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var product = new Product { Id = Guid.NewGuid(), Sku = "RICE", Name = "Rice", BaseUnitId = unit.Id, BaseUnit = unit, TaxId = tax.Id, Tax = tax, ReorderLevel = 1 };
        var kg = TestProductUnits.Base(product, "kg");
        db.AddRange(user.Role, user, unit, tax, inr, settings, supplier, customer, product);
        await db.SaveChangesAsync();
        await TaxFixtures.EnablePurchasesAsync(db);
        return new World(db, new PurchaseService(db, new ExchangeRateService(db)), ListPricedSales.For(db), new FinancialAccountService(db), new ExpenseService(db, new ExchangeRateService(db)),
            inr, supplier, customer, product, kg, user.Id);
    }

    private static Task<PurchaseOrder> Buy(World w, decimal qty = 10, decimal paid = 0m, string? notes = null, IReadOnlyList<AiAssistedField>? marks = null, string? key = null) =>
        w.Purchases.CreatePurchaseAsync(new CreatePurchaseInput(w.Supplier.Id, D, null, notes, PaymentMethod.Cash, paid,
            [new PurchaseLineInput(w.Product.Id, w.Kg.Id, qty, 50m, 0, 0)], null, key) { AiAssistedFields = marks }, w.UserId);

    private static Task<SalesInvoice> Sell(World w, decimal qty, decimal paid = 0m) =>
        w.Sales.CreateSaleAsync(new CreateSaleInput(w.Customer.Id, D, PaymentMethod.Cash, paid, [new SaleLineInput(w.Product.Id, w.Kg.Id, qty, 100m, 0)], null), w.UserId);

    private static async Task<ExpenseCategory> CategoryAsync(World w)
    {
        var c = new ExpenseCategory { Id = Guid.NewGuid(), Name = "Tea" };
        w.Db.ExpenseCategories.Add(c);
        await w.Db.SaveChangesAsync();
        return c;
    }

    private static string? Pick(string field, string expected, string? text) => field == expected ? text : null;

    // ---------------------------------------------------------------- the 20 save methods

    internal static async Task<SavePath> BuildAsync(string name)
    {
        var w = await SeedAsync();
        var db = w.Db;
        switch (name)
        {
            case "Adjustment":
                return new(AuditTargets.StockAdjustment, "reason", "notes", true, async (m, text, key) =>
                    (await new StockAdjustmentService(db).CreateAdjustmentAsync(
                        new CreateAdjustmentInput(w.Product.Id, w.Kg.Id, AdjustmentType.OpeningStock, AdjustmentDirection.Increase, 5m, 10m, text, key) { AiAssistedFields = m }, w.UserId)).Id,
                    async () => (await db.StockAdjustments.CountAsync()).ToString(), db);

            case "SalesReturn":
            {
                await Buy(w); var sale = await Sell(w, 5);
                return new(AuditTargets.SalesReturn, "reason", "notes", true, async (m, text, key) =>
                    (await w.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, D, text, [new SaleReturnLineInput(sale.Lines.Single().Id, null, 1)], null, key) { AiAssistedFields = m }, w.UserId)).Id,
                    async () => (await db.SalesReturns.CountAsync()).ToString(), db);
            }
            case "PurchaseReturn":
            {
                var p = await Buy(w);
                return new(AuditTargets.PurchaseReturn, "reason", "notes", true, async (m, text, key) =>
                    (await w.Purchases.CreateReturnAsync(new CreatePurchaseReturnInput(p.Id, D, text, [new PurchaseReturnLineInput(p.Lines.Single().Id, null, 1)], null, null, key) { AiAssistedFields = m }, w.UserId)).Id,
                    async () => (await db.PurchaseReturns.CountAsync()).ToString(), db);
            }
            case "SalesPaymentReversal":
            {
                await Buy(w); var sale = await Sell(w, 5, paid: 300m);
                var pay = await db.SalesPayments.AsNoTracking().SingleAsync(p => p.Kind == PaymentEntryKind.Payment);
                return new(AuditTargets.SalesPayment, "reason", "notes", false, async (m, text, _) =>
                {
                    await w.Sales.ReversePaymentAsync(sale.Id, pay.Id, new ReversePaymentInput(text) { AiAssistedFields = m }, w.UserId);
                    return (await db.SalesPayments.AsNoTracking().SingleAsync(p => p.ReversesPaymentId == pay.Id)).Id;
                }, async () => (await db.SalesPayments.CountAsync()).ToString(), db);
            }
            case "PurchasePaymentReversal":
            {
                var p = await Buy(w, paid: 400m);
                var pay = await db.PurchasePayments.AsNoTracking().SingleAsync(x => x.Kind == PaymentEntryKind.Payment);
                return new(AuditTargets.PurchasePayment, "reason", "notes", false, async (m, text, _) =>
                {
                    await w.Purchases.ReversePaymentAsync(p.Id, pay.Id, new ReversePaymentInput(text) { AiAssistedFields = m }, w.UserId);
                    return (await db.PurchasePayments.AsNoTracking().SingleAsync(x => x.ReversesPaymentId == pay.Id)).Id;
                }, async () => (await db.PurchasePayments.CountAsync()).ToString(), db);
            }
            case "FundingReason":
            case "FundingNotes":
            {
                var cash = await w.Accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 0m, D), w.UserId);
                var field = name == "FundingReason" ? "reason" : "notes";
                return new(AuditTargets.FinancialTransaction, field, "other", true, (m, text, key) =>
                    w.Accounts.FundAsync(new FundingInput(cash.Id, FundingSource.OwnerCapital, 100m, D, null, null, null, Pick(field, "reason", text), Pick(field, "notes", text)) { AiAssistedFields = m, IdempotencyKey = key }, w.UserId),
                    async () => (await db.FinancialTransactions.CountAsync(t => t.Type == FinancialTransactionType.Funding)).ToString(), db);
            }
            case "Transfer":
            {
                var from = await w.Accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 1000m, D), w.UserId);
                var to = await w.Accounts.CreateAsync(new CreateAccountInput("SBI", FinancialAccountKind.Bank, null, 0m, D), w.UserId);
                return new(AuditTargets.FinancialTransaction, "notes", "reason", true, async (m, text, key) =>
                {
                    await w.Accounts.TransferAsync(new TransferInput(from.Id, to.Id, 100m, D, text) { AiAssistedFields = m, IdempotencyKey = key }, w.UserId);
                    return (await db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Type == FinancialTransactionType.Transfer && t.Direction == MoneyDirection.Out)).Id;
                }, async () => (await db.FinancialTransactions.CountAsync(t => t.Type == FinancialTransactionType.Transfer)).ToString(), db);
            }
            case "Reverse":
            {
                var cash = await w.Accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 0m, D), w.UserId);
                var funding = await w.Accounts.FundAsync(new FundingInput(cash.Id, FundingSource.OwnerCapital, 100m, D, null, null, null, null, null), w.UserId);
                return new(AuditTargets.FinancialTransaction, "reason", "notes", true, async (m, text, key) =>
                {
                    var ids = await w.Accounts.ReverseAsync(new ReverseTransactionInput(funding, text!) { AiAssistedFields = m, IdempotencyKey = key }, w.UserId);
                    return ids![0];
                }, async () => (await db.FinancialTransactions.CountAsync(t => t.Type == FinancialTransactionType.Reversal)).ToString(), db);
            }
            case "PurchaseCreate":
                return new(AuditTargets.PurchaseOrder, "notes", "reason", true, async (m, text, key) => (await Buy(w, notes: text, marks: m, key: key)).Id,
                    async () => (await db.PurchaseOrders.CountAsync()).ToString(), db);

            case "PurchaseUpdateHeader":
            {
                var p = await Buy(w, notes: "original");
                return new(AuditTargets.PurchaseOrder, "notes", "reason", false, async (m, text, _) =>
                {
                    await w.Purchases.UpdateHeaderAsync(p.Id, new UpdatePurchaseHeaderInput("INV-9", text) { AiAssistedFields = m }, w.UserId, default);
                    return p.Id;
                }, async () => (await db.PurchaseOrders.AsNoTracking().SingleAsync()).Notes ?? "", db);
            }
            case "ExpenseCreate":
            {
                var c = await CategoryAsync(w);
                return new(AuditTargets.Expense, "notes", "reason", false, async (m, text, _) =>
                    (await w.Expenses.CreateAsync(new CreateExpenseInput(c.Id, D, w.Inr.Id, 20m, PaymentMethod.Cash, null, text) { AiAssistedFields = m }, w.UserId)).Id,
                    async () => (await db.Expenses.CountAsync()).ToString(), db);
            }
            case "ExpenseUpdate":
            {
                var c = await CategoryAsync(w);
                var e = await w.Expenses.CreateAsync(new CreateExpenseInput(c.Id, D, w.Inr.Id, 20m, PaymentMethod.Cash, null, "original"), w.UserId);
                return new(AuditTargets.Expense, "notes", "reason", false, async (m, text, _) =>
                {
                    await w.Expenses.UpdateAsync(e.Id, new UpdateExpenseInput(c.Id, null, text) { AiAssistedFields = m }, w.UserId, default);
                    return e.Id;
                }, async () => (await db.Expenses.AsNoTracking().SingleAsync()).Notes ?? "", db);
            }
            default: throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    public static TheoryData<string> AllPaths() => new()
    {
        "Adjustment", "SalesReturn", "PurchaseReturn", "SalesPaymentReversal", "PurchasePaymentReversal", "FundingReason", "FundingNotes",
        "Transfer", "Reverse", "PurchaseCreate", "PurchaseUpdateHeader", "ExpenseCreate", "ExpenseUpdate",
    };

    public static TheoryData<string> ReplayPaths() => new() { "Adjustment", "SalesReturn", "PurchaseReturn", "FundingReason", "FundingNotes", "Transfer", "Reverse", "PurchaseCreate" };

    public static TheoryData<string> SingleFieldPaths() => new()
    {
        "Adjustment", "SalesReturn", "PurchaseReturn", "SalesPaymentReversal", "PurchasePaymentReversal", "Transfer", "Reverse", "PurchaseCreate", "PurchaseUpdateHeader", "ExpenseCreate", "ExpenseUpdate",
    };

    private static IReadOnlyList<AiAssistedField> Mark(SavePath p, AiAssistMode mode = AiAssistMode.TranslateToEnglish, string? lang = "ml-Latn") => [AiAudit.F(p.Field, mode, lang)];

    // ---------------------------------------------------------------- tests

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithTheMarker_WritesExactlyOneEvent_OnTheRightTarget_WithNoFreeText(string path)
    {
        var p = await BuildAsync(path);

        var target = await p.Save(Mark(p), Text, null);

        var e = Assert.Single(await AiAudit.EventsAsync(p.Db));
        AiAudit.AssertMarker(e, p.TargetType, target, p.Field, AiAssistMode.TranslateToEnglish, "ml-Latn", Text);
        Assert.NotEqual(Guid.Empty, e.ActorUserId ?? Guid.Empty);
    }

    [Theory]
    [MemberData(nameof(ReplayPaths))]
    public async Task Save_ReplayedWithTheSameIdempotencyKey_WritesTheMarkerOnce(string path)
    {
        var p = await BuildAsync(path);
        var marks = Mark(p);

        var first = await p.Save(marks, Text, "key-1");
        var before = await p.Snapshot();
        await p.Save(marks, Text, "key-1");

        Assert.Equal(before, await p.Snapshot());
        var e = Assert.Single(await AiAudit.EventsAsync(p.Db));
        Assert.Equal(first, e.TargetId);
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithABlankValue_WritesNoEvent_AndTheDocumentIsStillSaved(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();
        // Reverse requires a reason and creates nothing from a blank one, so it uses a one-space value only where the method accepts it.
        var blank = path == "Reverse" ? null : "   ";
        if (blank is null) { await Assert.ThrowsAsync<DomainValidationException>(() => p.Save(Mark(p), "   ", null)); Assert.Empty(await AiAudit.EventsAsync(p.Db)); return; }

        await p.Save(Mark(p), blank, null);

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
        Assert.NotEqual(before, await p.Snapshot());
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithoutTheMarker_WritesNoEvent_AndBehavesAsBefore(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        await p.Save(null, Text, null);

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
        Assert.NotEqual(before, await p.Snapshot());
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithAnEmptyMarkerList_WritesNoEvent(string path)
    {
        var p = await BuildAsync(path);

        await p.Save([], Text, null);

        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    [Theory]
    [MemberData(nameof(SingleFieldPaths))]
    public async Task Save_WithAFieldTheMethodDoesNotAllow_Is400OnAiAssistedFields_AndSavesNothing(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => p.Save([AiAudit.F(p.Disallowed)], Text, null));

        Assert.Equal("aiAssistedFields", ex.Field);
        p.Db.ChangeTracker.Clear();
        Assert.Equal(before, await p.Snapshot());
        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    [Theory]
    [MemberData(nameof(AllPaths))]
    public async Task Save_WithAnUnknownField_AThirdEntryOrADuplicate_Is400_AndSavesNothing(string path)
    {
        var p = await BuildAsync(path);
        var before = await p.Snapshot();

        foreach (var bad in new IReadOnlyList<AiAssistedField>[]
                 {
                     [AiAudit.F("summary")], [AiAudit.F(p.Field), AiAudit.F(p.Field)], [AiAudit.F(p.Field), AiAudit.F(p.Field == "reason" ? "notes" : "reason"), AiAudit.F("x")], [AiAudit.F(p.Field, language: "fr")],
                 })
        {
            var ex = await Assert.ThrowsAsync<DomainValidationException>(() => p.Save(bad, Text, null));
            Assert.Equal("aiAssistedFields", ex.Field);
        }

        p.Db.ChangeTracker.Clear();
        Assert.Equal(before, await p.Snapshot());
        Assert.Empty(await AiAudit.EventsAsync(p.Db));
    }

    // ---------------------------------------------------------------- funding: two fields

    [Fact]
    public async Task Funding_WithReasonAndNotesMarkers_WritesTwoEvents_OneEach_OnTheFundingTransaction()
    {
        var w = await SeedAsync();
        var cash = await w.Accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 0m, D), w.UserId);

        var id = await w.Accounts.FundAsync(new FundingInput(cash.Id, FundingSource.OwnerCapital, 100m, D, null, null, null, "Owner top-up reason", "Owner top-up notes")
            { AiAssistedFields = [AiAudit.F("reason", AiAssistMode.Shorter, "en"), AiAudit.F("notes", AiAssistMode.CorrectEnglish, "ml")] }, w.UserId);

        var events = await AiAudit.EventsAsync(w.Db);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(id, e.TargetId));
        AiAudit.AssertMarker(events.Single(e => e.After!.Contains("\"reason\"")), AuditTargets.FinancialTransaction, id, "reason", AiAssistMode.Shorter, "en", "Owner top-up reason", "Owner top-up notes");
        AiAudit.AssertMarker(events.Single(e => e.After!.Contains("\"notes\"")), AuditTargets.FinancialTransaction, id, "notes", AiAssistMode.CorrectEnglish, "ml", "Owner top-up reason", "Owner top-up notes");
    }

    [Fact]
    public async Task Funding_WithBothMarkers_ButOnlyTheReasonSaved_WritesOneEvent()
    {
        var w = await SeedAsync();
        var cash = await w.Accounts.CreateAsync(new CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 0m, D), w.UserId);

        await w.Accounts.FundAsync(new FundingInput(cash.Id, FundingSource.OwnerCapital, 100m, D, null, null, null, "Owner top-up", "  ")
            { AiAssistedFields = [AiAudit.F("reason"), AiAudit.F("notes")] }, w.UserId);

        var e = Assert.Single(await AiAudit.EventsAsync(w.Db));
        Assert.Contains("\"reason\"", e.After);
    }

    // ---------------------------------------------------------------- same SaveChanges as the document

    [Fact]
    public async Task Adjustment_RefusedForStock_WritesNoMarker_BecauseTheEventRidesTheDocumentsSave()
    {
        var w = await SeedAsync();

        await Assert.ThrowsAsync<DomainValidationException>(() => new StockAdjustmentService(w.Db).CreateAdjustmentAsync(
            new CreateAdjustmentInput(w.Product.Id, w.Kg.Id, AdjustmentType.Damage, AdjustmentDirection.Decrease, 5m, null, Text) { AiAssistedFields = [AiAudit.F("reason")] }, w.UserId));

        w.Db.ChangeTracker.Clear();
        Assert.Empty(await w.Db.StockAdjustments.ToListAsync());
        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }

    [Fact]
    public async Task Expense_WithAnInvalidCategory_WritesNoMarker()
    {
        var w = await SeedAsync();

        await Assert.ThrowsAsync<DomainValidationException>(() => w.Expenses.CreateAsync(
            new CreateExpenseInput(Guid.NewGuid(), D, w.Inr.Id, 20m, PaymentMethod.Cash, null, Text) { AiAssistedFields = [AiAudit.F("notes")] }, w.UserId));

        w.Db.ChangeTracker.Clear();
        Assert.Empty(await w.Db.Expenses.ToListAsync());
        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }

    // ---------------------------------------------------------------- update paths (G-API5: the marker is per save; later edits do not retract it)

    [Fact]
    public async Task PurchaseUpdateHeader_AfterAMarkedCreate_AddsASecondEvent_AndLeavesTheFirst()
    {
        var w = await SeedAsync();
        var p = await Buy(w, notes: Text, marks: [AiAudit.F("notes")]);

        await w.Purchases.UpdateHeaderAsync(p.Id, new UpdatePurchaseHeaderInput("INV-1", "edited by hand"), w.UserId, default);
        await w.Purchases.UpdateHeaderAsync(p.Id, new UpdatePurchaseHeaderInput("INV-1", "edited again") { AiAssistedFields = [AiAudit.F("notes", AiAssistMode.Shorter, null)] }, w.UserId, default);

        var events = await AiAudit.EventsAsync(w.Db);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(p.Id, e.TargetId));
    }

    // CHANGED: the service no longer accepts a missing user (userId is a required parameter; the controller always supplies it),
    // so the old "marker without a user throws" tests became "marker with the acting user saves text and event together".
    [Fact]
    public async Task PurchaseUpdateHeader_MarkerWithAUser_SavesTheTextAndOneEvent()
    {
        var w = await SeedAsync();
        var p = await Buy(w, notes: "original");

        await w.Purchases.UpdateHeaderAsync(p.Id, new UpdatePurchaseHeaderInput("INV-1", Text) { AiAssistedFields = [AiAudit.F("notes")] }, w.UserId, default);

        w.Db.ChangeTracker.Clear();
        Assert.Equal(Text, (await w.Db.PurchaseOrders.AsNoTracking().SingleAsync()).Notes);
        var ev = Assert.Single(await AiAudit.EventsAsync(w.Db));
        Assert.Equal(p.Id, ev.TargetId);
    }

    [Fact]
    public async Task PurchaseUpdateHeader_WithoutAMarker_StillWorks_AndBlankMarkedValueWritesNoEvent()
    {
        var w = await SeedAsync();
        var p = await Buy(w, notes: "original");

        await w.Purchases.UpdateHeaderAsync(p.Id, new UpdatePurchaseHeaderInput("INV-1", "changed"), w.UserId, default);
        await w.Purchases.UpdateHeaderAsync(p.Id, new UpdatePurchaseHeaderInput("INV-1", "   ") { AiAssistedFields = [AiAudit.F("notes")] }, w.UserId, default);   // blank: no marker

        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }

    [Fact]
    public async Task ExpenseUpdate_MarkerWithAUser_SavesTheTextAndOneEvent()
    {
        var w = await SeedAsync();
        var c = await CategoryAsync(w);
        var e = await w.Expenses.CreateAsync(new CreateExpenseInput(c.Id, D, w.Inr.Id, 20m, PaymentMethod.Cash, null, "original"), w.UserId);

        await w.Expenses.UpdateAsync(e.Id, new UpdateExpenseInput(c.Id, null, Text) { AiAssistedFields = [AiAudit.F("notes")] }, w.UserId, default);

        w.Db.ChangeTracker.Clear();
        Assert.Equal(Text, (await w.Db.Expenses.AsNoTracking().SingleAsync()).Notes);
        Assert.Single(await AiAudit.EventsAsync(w.Db));
    }

    [Fact]
    public async Task ExpenseUpdate_WithoutAMarker_StillWorks_AndBlankMarkedValueWritesNoEvent()
    {
        var w = await SeedAsync();
        var c = await CategoryAsync(w);
        var e = await w.Expenses.CreateAsync(new CreateExpenseInput(c.Id, D, w.Inr.Id, 20m, PaymentMethod.Cash, null, "original"), w.UserId);

        await w.Expenses.UpdateAsync(e.Id, new UpdateExpenseInput(c.Id, null, "changed"), w.UserId, default);
        await w.Expenses.UpdateAsync(e.Id, new UpdateExpenseInput(c.Id, null, "  ") { AiAssistedFields = [AiAudit.F("notes")] }, w.UserId, default);

        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }

    // ---------------------------------------------------------------- review fixes

    [Fact]
    public async Task Expense_WithAnUndefinedAiAssistMode_Throws400OnAiAssistedFields_AndSavesNothing()
    {
        var w = await SeedAsync();
        var c = await CategoryAsync(w);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Expenses.CreateAsync(
            new CreateExpenseInput(c.Id, D, w.Inr.Id, 20m, PaymentMethod.Cash, null, Text) { AiAssistedFields = [AiAudit.F("notes", (AiAssistMode)99)] }, w.UserId));

        Assert.Equal("aiAssistedFields", ex.Field);
        w.Db.ChangeTracker.Clear();
        Assert.Empty(await w.Db.Expenses.ToListAsync());
        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }

    [Fact]
    public async Task PurchasePaymentReversal_WithoutAMarker_Succeeds_AndWritesNoEvent()
    {
        var w = await SeedAsync();
        var p = await Buy(w, paid: 400m);
        var pay = await w.Db.PurchasePayments.AsNoTracking().SingleAsync(x => x.Kind == PaymentEntryKind.Payment);

        // null and empty marker lists must not reach the reversal lookup (best-effort marker, D6); the reversal itself goes through.
        await w.Purchases.ReversePaymentAsync(p.Id, pay.Id, new ReversePaymentInput("wrong account"), w.UserId);

        Assert.Single(await w.Db.PurchasePayments.AsNoTracking().Where(x => x.ReversesPaymentId == pay.Id).ToListAsync());
        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }

    [Fact]
    public async Task PurchasePaymentReversal_WithAnEmptyMarkerList_Succeeds_AndWritesNoEvent()
    {
        var w = await SeedAsync();
        var p = await Buy(w, paid: 400m);
        var pay = await w.Db.PurchasePayments.AsNoTracking().SingleAsync(x => x.Kind == PaymentEntryKind.Payment);

        await w.Purchases.ReversePaymentAsync(p.Id, pay.Id, new ReversePaymentInput("wrong account") { AiAssistedFields = [] }, w.UserId);

        Assert.Single(await w.Db.PurchasePayments.AsNoTracking().Where(x => x.ReversesPaymentId == pay.Id).ToListAsync());
        Assert.Empty(await AiAudit.EventsAsync(w.Db));
    }
}
