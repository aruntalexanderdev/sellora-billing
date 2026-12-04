using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TaxProfiles;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Reports;

/// <summary>
/// Characterization (golden JSON) tests for the eleven P4b report endpoints (purchases, stock-movement, hsn-summary, vat-summary, purchase-payments, sales-payments, supplier-outstanding,
/// expenses, cash-flow, cash-bank, payment-methods), captured BEFORE their queries move behind the shared report queries (PD-D49 / AC45): the screen JSON must stay byte-identical.
/// Same plumbing as <see cref="ReportGoldenTests"/>: fixed ids and literal dates, <c>WRITE_GOLDEN=1</c> writes only missing files.
/// </summary>
public class ReportGoldenP4bTests
{
    private static Guid G(int block, int n) => new($"{block:x8}-0000-4000-8000-{n:D12}");

    private static readonly Guid Blr = G(0xb0, 1);
    private static readonly Guid UserId = G(0x01, 1);
    private static readonly DateOnly Sep1 = new(2026, 9, 1);
    private static readonly DateOnly Sep30 = new(2026, 9, 30);

    // ------------------------------------------------------------------ plumbing

    private static string GoldenPath(string name, [CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Golden", name + ".json");

    private static async Task AssertGoldenAsync(string name, object? value)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new JsonStringEnumConverter());
        var json = JsonSerializer.Serialize(value, value!.GetType(), options);

        var path = GoldenPath(name);
        if (!File.Exists(path) && Environment.GetEnvironmentVariable("WRITE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, json);
        }
        Assert.Equal((await File.ReadAllTextAsync(path)).ReplaceLineEndings(), json.ReplaceLineEndings());
    }

    private static object Ok<T>(ActionResult<T> r) => Assert.IsType<OkObjectResult>(r.Result).Value!;

    private static T WithHttp<T>(T c) where T : ControllerBase
    {
        c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return c;
    }

    private static ReportsController Reports(SelloraDbContext db, params string[] permissions) => WithHttp(new ReportsController(db, new FakeEffectivePermissions(permissions)));
    private static AccountsReportsController Accounts(SelloraDbContext db, params string[] permissions) => WithHttp(new AccountsReportsController(db, new FakeEffectivePermissions(permissions)));

    // ------------------------------------------------------------------ the world: purchases, payments, expenses, money, movements

    private static Unit FixedUnit(Unit u, int n) { u.Id = G(0x60, n); return u; }

    private static PurchaseOrder Po(int n, string no, DateOnly date, Guid branch, Supplier supplier, Currency currency, decimal rate, PurchaseStatus status, decimal sub, decimal tax, decimal other,
        decimal grand, decimal paid, decimal originalGrand, decimal originalPaid, decimal? taxable, decimal returned = 0m, decimal originalReturned = 0m, params (TaxComponentKind Kind, bool Component, decimal Tax)[] taxes)
    {
        var po = new PurchaseOrder
        {
            Id = G(0xa0, n), PurchaseNo = no, PurchaseDate = date, BranchId = branch, StockLocationId = DefaultTenant.MainStoreLocationId, SupplierId = supplier.Id, Supplier = supplier,
            CurrencyId = currency.Id, Currency = currency, ExchangeRateToBase = rate, Status = status, Subtotal = sub, TaxTotal = tax, OtherChargesTotal = other, GrandTotal = grand, PaidAmount = paid,
            OriginalGrandTotal = originalGrand, OriginalPaidAmount = originalPaid, TaxableTotal = taxable, ReturnedAmount = returned, OriginalReturnedAmount = originalReturned,
            CreatedByUserId = UserId, CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero),
        };
        var line = new PurchaseOrderLine { Id = G(0xa1, n), PurchaseOrderId = po.Id, ProductId = G(0x10, 1), Qty = 1m, BaseQty = 1m, TaxableValue = sub, TaxAmount = tax, LineTotal = grand };
        var k = 0;
        foreach (var (kind, component, amount) in taxes)
        {
            line.Taxes.Add(new PurchaseOrderLineTax
            {
                Id = G(0xa2, n * 10 + ++k), PurchaseOrderLineId = line.Id, TaxComponentId = component ? G(0x12, (int)kind + 1) : null, ComponentCode = kind.ToString(), Kind = kind,
                Method = TaxCalculationMethod.Percent, RatePercent = 2.5m, BaseAmount = sub, TaxAmount = amount, Treatment = component ? TaxTreatment.Taxable : null,
            });
        }
        po.Lines.Add(line);
        return po;
    }

    private static SalesInvoice Invoice(int n, string no, DateOnly date, Customer customer, decimal grand, decimal paid, SalesStatus status = SalesStatus.Completed) => new()
    {
        Id = G(0x20, n), InvoiceNo = no, InvoiceDate = date, BranchId = DefaultTenant.BranchId, StockLocationId = DefaultTenant.MainStoreLocationId, CustomerId = customer.Id, Customer = customer,
        PaymentMethod = PaymentMethod.Cash, Status = status, Subtotal = grand, GrandTotal = grand, PaidAmount = paid, TaxableTotal = grand, CreatedByUserId = UserId,
        CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero),
    };

    internal sealed record World(SelloraDbContext Db, FinancialAccount Cash, FinancialAccount Shared);

    private static FinancialTransaction Tx(int n, FinancialTransactionType type, MoneyDirection dir, DateOnly date, decimal amount, FinancialAccount? account, PaymentMethod method = PaymentMethod.Cash,
        Guid? purchasePayment = null, Guid? salesPayment = null, Guid? expense = null, FundingSource? funding = null, Guid? reversalOf = null, DateTimeOffset? reconciled = null) => new()
    {
        Id = G(0xd0, n), Type = type, Direction = dir, Status = FinancialTransactionStatus.Active, TransactionDate = date, Amount = amount, ExchangeRateToBase = 1m, BaseAmount = amount,
        PaymentMethod = method, AccountId = account?.Id, Account = account, PurchasePaymentId = purchasePayment, SalesPaymentId = salesPayment, ExpenseId = expense, FundingSource = funding,
        ReversalOfTransactionId = reversalOf, ReconciledAt = reconciled, CurrencyId = G(0x50, 1), CreatedByUserId = UserId, CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero),
    };

    /// <summary>
    /// Four purchases (two suppliers, two branches, one USD, one cancelled), their payment ledger, three customers' invoices with payments, expenses, a cash and a shared bank account with
    /// movements of every type, and stock movements of a pen (box 10) and rice.
    /// </summary>
    internal static async Task<World> SeedAsync()
    {
        var db = TestDb.NewInMemory();
        var inr = new Currency { Id = G(0x50, 1), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var usd = new Currency { Id = G(0x50, 3), Code = "USD", Name = "US Dollar", Symbol = "$" };
        var role = new Role { Id = G(0x03, 1), Name = "Administrator", IsSystem = true };
        var user = new User { Id = UserId, FirstName = "Ravi", LastName = "Krishnan", Username = "admin", Email = "admin@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role };
        db.AddRange(inr, usd, role, user, new BusinessSettings { Id = G(0x50, 2), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id });
        db.Branches.Add(new Branch { Id = Blr, CompanyId = DefaultTenant.CompanyId, Code = "BLR", Name = "Bengaluru", IsActive = true });

        var annapoorna = new Supplier { Id = G(0x31, 1), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var global = new Supplier { Id = G(0x31, 2), Name = "Global Ingredients", CurrencyId = usd.Id };
        var kavitha = new Customer { Id = G(0x30, 2), Name = "Kavitha Stores" };
        var mumbai = new Customer { Id = G(0x30, 3), Name = "Mumbai Traders" };
        db.AddRange(annapoorna, global, kavitha, mumbai);

        var main = DefaultTenant.BranchId;
        var p1 = Po(1, "PUR-0001", Sep1, main, annapoorna, inr, 1m, PurchaseStatus.Completed, 1000m, 50m, 0m, 1050m, 1050m, 1050m, 1050m, 1000m, taxes: [(TaxComponentKind.Cgst, true, 25m), (TaxComponentKind.Sgst, true, 25m)]);
        var p2 = Po(2, "PUR-0002", new DateOnly(2026, 9, 5), main, global, usd, 83.2m, PurchaseStatus.Completed, 8000m, 320m, 0m, 8320m, 0m, 100m, 0m, null, taxes: [(TaxComponentKind.Igst, true, 320m)]);
        var p3 = Po(3, "PUR-0003", new DateOnly(2026, 9, 5), Blr, annapoorna, inr, 1m, PurchaseStatus.Completed, 500m, 25m, 25m, 550m, 200m, 550m, 200m, 525m, returned: 50m, originalReturned: 50m, taxes: [(TaxComponentKind.Other, false, 25m)]);
        var p4 = Po(4, "PUR-0004", new DateOnly(2026, 9, 10), main, annapoorna, inr, 1m, PurchaseStatus.Cancelled, 300m, 0m, 0m, 300m, 300m, 300m, 300m, 300m, taxes: []);
        db.PurchaseOrders.AddRange(p1, p2, p3, p4);

        var i1 = Invoice(1, "INV-0001", Sep1, kavitha, 1050m, 1050m);
        var i2 = Invoice(2, "INV-0002", new DateOnly(2026, 9, 5), mumbai, 2100m, 500m);
        var i3 = Invoice(3, "INV-0003", new DateOnly(2026, 9, 10), kavitha, 300m, 300m, SalesStatus.Cancelled);
        db.SalesInvoices.AddRange(i1, i2, i3);

        var cash = new FinancialAccount { Id = G(0xc0, 1), Name = "Main Cash", Kind = FinancialAccountKind.Cash, BranchId = main, CreatedByUserId = UserId };
        var shared = new FinancialAccount { Id = G(0xc0, 2), Name = "HDFC Current", Kind = FinancialAccountKind.Bank, BranchId = null, CreatedByUserId = UserId };
        var old = new FinancialAccount { Id = G(0xc0, 3), Name = "Old Drawer", Kind = FinancialAccountKind.Cash, BranchId = main, IsActive = false, CreatedByUserId = UserId };
        db.AddRange(cash, shared, old);

        PurchasePayment Pp(int n, PurchaseOrder po, PaymentEntryKind kind, DateOnly date, decimal amount, decimal rate, PaymentMethod method, string? reason = null, string? reference = null) => new()
        {
            Id = G(0xe0, n), PurchaseOrderId = po.Id, PurchaseOrder = po, Kind = kind, PaymentDate = date, Amount = amount, ExchangeRateToBase = rate, BaseAmount = amount * rate, PaymentMethod = method,
            Reason = reason, Reference = reference, CreatedByUserId = UserId, CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(11, n)), TimeSpan.Zero),
        };
        var pp1 = Pp(1, p1, PaymentEntryKind.Payment, Sep1, 1050m, 1m, PaymentMethod.Cash);
        var pp2 = Pp(2, p3, PaymentEntryKind.Payment, new DateOnly(2026, 9, 5), 500m, 1m, PaymentMethod.Upi, reference: "UTR-77");
        var pp3 = Pp(3, p3, PaymentEntryKind.Reversal, new DateOnly(2026, 9, 6), 300m, 1m, PaymentMethod.Upi, reason: "wrong party");
        var pp4 = Pp(4, p2, PaymentEntryKind.Payment, new DateOnly(2026, 9, 5), 100m, 83.2m, PaymentMethod.BankTransfer);
        var pp5 = Pp(5, p1, PaymentEntryKind.Refund, new DateOnly(2026, 9, 8), 50m, 1m, PaymentMethod.Cash, reason: "short supply");
        db.PurchasePayments.AddRange(pp1, pp2, pp3, pp4, pp5);

        SalesPayment Sp(int n, SalesInvoice inv, PaymentEntryKind kind, DateOnly date, decimal amount, PaymentMethod method, string? reference = null, string? last4 = null, CardNetwork? network = null) => new()
        {
            Id = G(0xe8, n), SalesInvoiceId = inv.Id, SalesInvoice = inv, Kind = kind, PaymentDate = date, Amount = amount, ExchangeRateToBase = 1m, BaseAmount = amount, PaymentMethod = method,
            Reference = reference, CardLast4 = last4, CardNetwork = network, CreatedByUserId = UserId, CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(12, n)), TimeSpan.Zero),
        };
        var sp1 = Sp(1, i1, PaymentEntryKind.Payment, Sep1, 1050m, PaymentMethod.Cash);
        var sp2 = Sp(2, i2, PaymentEntryKind.Payment, new DateOnly(2026, 9, 5), 500m, PaymentMethod.Upi, "UTR-1");
        var sp3 = Sp(3, i3, PaymentEntryKind.Payment, new DateOnly(2026, 9, 10), 300m, PaymentMethod.Card, "AUTH9", "4242", CardNetwork.Visa);
        var sp4 = Sp(4, i1, PaymentEntryKind.Refund, new DateOnly(2026, 9, 9), 100m, PaymentMethod.Cash);
        db.SalesPayments.AddRange(sp1, sp2, sp3, sp4);

        var rent = new ExpenseCategory { Id = G(0xf0, 1), Name = "Rent" };
        var power = new ExpenseCategory { Id = G(0xf0, 2), Name = "Electricity" };
        db.AddRange(rent, power);
        Expense Ex(int n, string no, ExpenseCategory c, DateOnly date, decimal amount, decimal rate, Currency currency, PaymentMethod method, ExpenseStatus status = ExpenseStatus.Active, string? reference = null) => new()
        {
            Id = G(0xf1, n), ExpenseNo = no, CategoryId = c.Id, Category = c, ExpenseDate = date, Amount = amount, CurrencyId = currency.Id, Currency = currency, ExchangeRateToBase = rate, BaseAmount = amount * rate,
            PaymentMethod = method, Status = status, Reference = reference, CreatedByUserId = UserId,
        };
        var e1 = Ex(1, "EXP-0001", rent, Sep1, 300m, 1m, inr, PaymentMethod.Cash, reference: "June rent");
        var e2 = Ex(2, "EXP-0002", power, new DateOnly(2026, 9, 6), 120m, 1m, inr, PaymentMethod.Upi);
        var e3 = Ex(3, "EXP-0003", power, new DateOnly(2026, 9, 12), 10m, 83.2m, usd, PaymentMethod.BankTransfer);
        var e4 = Ex(4, "EXP-0004", rent, new DateOnly(2026, 9, 14), 999m, 1m, inr, PaymentMethod.Cash, ExpenseStatus.Cancelled);
        db.Expenses.AddRange(e1, e2, e3, e4);

        var reversedTransferLeg = Tx(6, FinancialTransactionType.Transfer, MoneyDirection.Out, new DateOnly(2026, 9, 12), 2000m, cash, PaymentMethod.BankTransfer);
        db.FinancialTransactions.AddRange(
            Tx(1, FinancialTransactionType.OpeningBalance, MoneyDirection.In, new DateOnly(2026, 8, 1), 10000m, cash, reconciled: DateTimeOffset.UnixEpoch),
            Tx(2, FinancialTransactionType.CustomerPayment, MoneyDirection.In, Sep1, 1050m, cash, salesPayment: sp1.Id),
            Tx(3, FinancialTransactionType.SupplierPayment, MoneyDirection.Out, Sep1, 1050m, cash, purchasePayment: pp1.Id),
            Tx(4, FinancialTransactionType.ExpensePayment, MoneyDirection.Out, new DateOnly(2026, 9, 5), 300m, cash, expense: e1.Id),
            Tx(5, FinancialTransactionType.CustomerPayment, MoneyDirection.In, new DateOnly(2026, 9, 5), 500m, shared, PaymentMethod.Upi, salesPayment: sp2.Id),
            reversedTransferLeg,
            Tx(7, FinancialTransactionType.Transfer, MoneyDirection.In, new DateOnly(2026, 9, 12), 2000m, shared, PaymentMethod.BankTransfer),
            Tx(8, FinancialTransactionType.Funding, MoneyDirection.In, new DateOnly(2026, 9, 10), 5000m, shared, PaymentMethod.BankTransfer, funding: FundingSource.OwnerCapital),
            Tx(9, FinancialTransactionType.SupplierRefund, MoneyDirection.In, new DateOnly(2026, 9, 8), 50m, cash, purchasePayment: pp5.Id),
            Tx(10, FinancialTransactionType.CustomerRefund, MoneyDirection.Out, new DateOnly(2026, 9, 9), 100m, cash, salesPayment: sp4.Id),
            Tx(11, FinancialTransactionType.PaymentReversal, MoneyDirection.Out, new DateOnly(2026, 9, 6), 500m, shared, PaymentMethod.Upi),
            Tx(12, FinancialTransactionType.Reversal, MoneyDirection.In, new DateOnly(2026, 9, 13), 2000m, cash, PaymentMethod.BankTransfer, reversalOf: reversedTransferLeg.Id),
            Tx(13, FinancialTransactionType.SupplierPayment, MoneyDirection.Out, new DateOnly(2026, 8, 20), 400m, cash),
            Tx(14, FinancialTransactionType.ExpensePayment, MoneyDirection.Out, new DateOnly(2026, 10, 20), 999m, cash));

        // Stock movements: a pen (piece base, box of 10) and rice (kg)
        var (kg, pc, box) = (FixedUnit(TestUnits.Kilogram(), 1), FixedUnit(TestUnits.Piece(), 3), FixedUnit(TestUnits.Box(), 4));
        var tax = new Tax { Id = G(0x11, 1), Name = "GST 5%", RatePercent = 5m };
        Product Prod(int n, string sku, string name, Unit baseUnit) => new() { Id = G(0x70, n), Sku = sku, Name = name, BaseUnitId = baseUnit.Id, BaseUnit = baseUnit, TaxId = tax.Id, Tax = tax, ReorderLevel = 1m, Category = "Grocery" };
        var pen = Prod(2, "PEN", "Pen", pc);
        var rice = Prod(3, "RICE", "Rice", kg);
        var penBase = new ProductUnit { Id = G(0x71, 2), ProductId = pen.Id, Product = pen, UnitId = pc.Id, Unit = pc, IsBaseUnit = true, InnerQuantity = 1m, ConversionFactorToBase = 1m, SortOrder = 0 };
        var penBox = new ProductUnit { Id = G(0x71, 3), ProductId = pen.Id, Product = pen, UnitId = box.Id, Unit = box, InnerProductUnitId = penBase.Id, InnerQuantity = 10m, ConversionFactorToBase = 10m, SortOrder = 1 };
        var riceBase = new ProductUnit { Id = G(0x71, 5), ProductId = rice.Id, Product = rice, UnitId = kg.Id, Unit = kg, IsBaseUnit = true, InnerQuantity = 1m, ConversionFactorToBase = 1m, SortOrder = 0 };
        db.AddRange(kg, pc, box, tax, pen, rice, penBase, penBox, riceBase);

        StockMovement Mv(int n, Product p, StockMovementType type, decimal qty, DateTimeOffset at, string refType, string refNo, decimal? entered = null, ProductUnit? enteredUnit = null, AdjustmentType? reason = null) => new()
        {
            Id = G(0x80, n), ProductId = p.Id, Product = p, StockLocationId = DefaultTenant.MainStoreLocationId, Type = type, QuantityBaseUnits = qty, ReferenceType = refType, ReferenceId = G(0x81, n), ReferenceNo = refNo,
            UserId = UserId, User = user, OccurredAt = at, ReasonCode = reason, EnteredQuantity = entered, EnteredProductUnitId = enteredUnit?.Id, EnteredProductUnit = enteredUnit,
            EnteredUnitCode = enteredUnit?.Unit.ShortCode, ConversionFactorSnapshot = enteredUnit?.ConversionFactorToBase,
        };
        DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 9, day, hour, minute, 0, TimeSpan.Zero);
        db.StockMovements.AddRange(
            Mv(1, pen, StockMovementType.Purchase, 100m, At(1, 10), "PurchaseOrder", "PUR-0001", 10m, penBox),
            Mv(2, pen, StockMovementType.Sale, -3m, At(2, 11), "SalesInvoice", "INV-0001", 3m, penBase),
            Mv(3, pen, StockMovementType.Adjustment, -2m, At(3, 12), "StockAdjustment", "ADJ-0001", 2m, penBase, AdjustmentType.Damage),
            Mv(4, rice, StockMovementType.Purchase, 50.5m, At(4, 9), "PurchaseOrder", "PUR-0002", 50.5m, riceBase),
            Mv(5, rice, StockMovementType.Sale, -0.25m, At(30, 23, 30), "SalesInvoice", "INV-0002", 0.25m, riceBase));

        await db.SaveChangesAsync();
        return new World(db, cash, shared);
    }

    // ------------------------------------------------------------------ purchases

    [Fact]
    public async Task Purchases_Page1OfAll_MatchesTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("purchases-all-p1", Ok(await Reports(w.Db, "Reports.Purchase").Purchases(null, null, null, null, page: 1, pageSize: 2, branchId: null, ct: default)));
    }

    [Fact]
    public async Task Purchases_Page2OfAll_MatchesTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("purchases-all-p2", Ok(await Reports(w.Db, "Reports.Purchase").Purchases(null, null, null, null, page: 2, pageSize: 2, branchId: null, ct: default)));
    }

    [Fact]
    public async Task Purchases_SupplierBranchAndDateFilters_MatchTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("purchases-filtered", Ok(await Reports(w.Db, "Reports.Purchase").Purchases("pur", G(0x31, 1), Sep1, Sep30, page: 1, pageSize: 20, branchId: Blr, ct: default)));
    }

    // ------------------------------------------------------------------ stock-movement

    [Fact]
    public async Task StockMovement_Page1OfAll_MatchesTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("stock-movement-all-p1", Ok(await Reports(w.Db, "Inventory.View", "Reports.Movement").StockMovement(null, null, null, null, page: 1, pageSize: 2, ct: default)));
    }

    [Fact]
    public async Task StockMovement_Page3OfAll_MatchesTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("stock-movement-all-p3", Ok(await Reports(w.Db, "Inventory.View", "Reports.Movement").StockMovement(null, null, null, null, page: 3, pageSize: 2, ct: default)));
    }

    [Fact]
    public async Task StockMovement_TypeSearchDatesAndLocation_MatchTheGolden()
    {
        var w = await SeedAsync();
        var r = await Reports(w.Db, "Inventory.View", "Reports.Movement").StockMovement("pen", StockMovementType.Sale, Sep1, new DateOnly(2026, 9, 2), page: 1, pageSize: 20, stockLocationId: DefaultTenant.MainStoreLocationId, ct: default);
        await AssertGoldenAsync("stock-movement-filtered", Ok(r));
    }

    // ------------------------------------------------------------------ payments

    [Fact]
    public async Task PurchasePayments_All_MatchesTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("purchase-payments-all", Ok(await Accounts(w.Db, "Reports.Accounts").PurchasePayments(null, null, null, null, null, null, 1, 20, default)));
    }

    [Fact]
    public async Task PurchasePayments_Page2AndFilters_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("purchase-payments-p2", Ok(await c.PurchasePayments(null, null, null, null, null, null, 2, 2, default)));
        await AssertGoldenAsync("purchase-payments-filtered", Ok(await c.PurchasePayments("annapoorna", PaymentMethod.Upi, PaymentEntryKind.Payment, G(0x31, 1), Sep1, Sep30, 1, 20, default)));
    }

    [Fact]
    public async Task SalesPayments_All_MatchesTheGolden()
    {
        var w = await SeedAsync();
        await AssertGoldenAsync("sales-payments-all", Ok(await Accounts(w.Db, "Reports.Accounts").SalesPayments(null, null, null, null, null, null, 1, 20, default)));
    }

    [Fact]
    public async Task SalesPayments_Page2AndFilters_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("sales-payments-p2", Ok(await c.SalesPayments(null, null, null, null, null, null, 2, 2, default)));
        await AssertGoldenAsync("sales-payments-filtered", Ok(await c.SalesPayments("kav", null, PaymentEntryKind.Payment, G(0x30, 2), Sep1, Sep30, 1, 20, default)));
    }

    // ------------------------------------------------------------------ supplier outstanding, expenses

    [Fact]
    public async Task SupplierOutstanding_Page1AndOnlyOutstanding_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("supplier-outstanding-p1", Ok(await c.SupplierOutstanding(null, false, null, null, page: 1, pageSize: 1, ct: default)));
        await AssertGoldenAsync("supplier-outstanding-only", Ok(await c.SupplierOutstanding("a", true, Sep1, Sep30, page: 1, pageSize: 20, ct: default)));
    }

    [Fact]
    public async Task Expenses_DefaultAndIncludeCancelledAndFilters_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("expenses-default", Ok(await c.Expenses(null, null, null, false, null, null, 1, 20, default)));
        await AssertGoldenAsync("expenses-cancelled-p2", Ok(await c.Expenses(null, null, null, true, null, null, 2, 2, default)));
        await AssertGoldenAsync("expenses-filtered", Ok(await c.Expenses("rent", G(0xf0, 1), PaymentMethod.Cash, true, Sep1, Sep30, 1, 20, default)));
    }

    // ------------------------------------------------------------------ cash flow, cash & bank, payment methods

    [Fact]
    public async Task CashFlow_AllAndPeriod_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("cash-flow-all", Ok(await c.CashFlow(null, null, default)));
        await AssertGoldenAsync("cash-flow-period", Ok(await c.CashFlow(new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 12), default)));
    }

    [Fact]
    public async Task CashBank_AllAndPeriod_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("cash-bank-all", Ok(await c.CashBank(null, null, default)));
        await AssertGoldenAsync("cash-bank-period", Ok(await c.CashBank(new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 12), default)));
    }

    [Fact]
    public async Task CashBank_SharedAccountFiguresHiddenFromABranchLimitedReader_MatchTheGolden()
    {
        var w = await SeedAsync();
        // The reader holds Reports.Accounts for one branch only: the company-level (shared) account keeps its row but its figures are null (FI-D12).
        var c = WithHttp(new AccountsReportsController(w.Db, FakeScopedPermissions.AtBranch(DefaultTenant.BranchId, "Reports.Accounts")));
        await AssertGoldenAsync("cash-bank-hidden", Ok(await c.CashBank(null, null, default)));
    }

    [Fact]
    public async Task PaymentMethods_AllAndPeriod_MatchTheGolden()
    {
        var w = await SeedAsync();
        var c = Accounts(w.Db, "Reports.Accounts");
        await AssertGoldenAsync("payment-methods-all", Ok(await c.PaymentMethods(null, null, default)));
        await AssertGoldenAsync("payment-methods-period", Ok(await c.PaymentMethods(new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 9), default)));
    }

    // ------------------------------------------------------------------ hsn-summary and vat-summary

    private static TaxReportsController Tax(SelloraDbContext db) => WithHttp(new TaxReportsController(db));

    internal static async Task<TaxWorld> SeedTaxAsync(string country)
    {
        var w = await TaxWorld.CreateAsync(country, seed: false);
        var kg = FixedUnit(TestUnits.Kilogram(), 1);
        kg.Uqc = "KGS";
        var pc = FixedUnit(TestUnits.Piece(), 3);
        var tax = new Tax { Id = G(0x11, 1), Name = "Tax", RatePercent = 5m };
        var rice = new Product { Id = G(0x10, 1), Sku = "RICE", Name = "Rice", BaseUnitId = kg.Id, BaseUnit = kg, TaxId = tax.Id, Tax = tax, ReorderLevel = 1m };
        var pen = new Product { Id = G(0x10, 2), Sku = "PEN", Name = "Pen", BaseUnitId = pc.Id, BaseUnit = pc, TaxId = tax.Id, Tax = tax, ReorderLevel = 1m };
        var home = new State { Id = G(0x80, 1), CountryId = w.India.Id, Code = "KA", Name = "Karnataka", Kind = StateKind.State, GstStateCode = "29" };
        var emirate = new State { Id = G(0x80, 2), CountryId = w.Uae.Id, Code = "DU", Name = "Dubai", Kind = StateKind.State };
        var abu = new State { Id = G(0x80, 3), CountryId = w.Uae.Id, Code = "AD", Name = "Abu Dhabi", Kind = StateKind.State };
        w.Db.AddRange(kg, pc, tax, rice, pen, home, emirate, abu);
        var gst = country == "IN";
        w.Settings.StateId = gst ? home.Id : emirate.Id;
        w.Db.Branches.Add(new Branch { Id = Blr, CompanyId = DefaultTenant.CompanyId, Code = "BLR", Name = "Bengaluru", IsActive = true, StateId = gst ? home.Id : abu.Id });

        var n = 0;
        // One sale line: kind/treatment decide the tax rows (CGST+SGST or IGST for GST, VAT for the rest; legacy = one unsplit row with no component).
        void Sale(Guid branch, DateOnly date, Product product, string? hsn, decimal baseQty, decimal taxable, decimal rate, TaxTreatment? treatment, bool inter = false, SalesStatus status = SalesStatus.Completed)
        {
            n++;
            var amount = Math.Round(taxable * rate / 100m, 2);
            var inv = new SalesInvoice { Id = G(0x90, n), InvoiceNo = $"S-{n:D3}", BranchId = branch, InvoiceDate = date, PlaceOfSupplyStateId = gst ? home.Id : emirate.Id, Status = status, TaxTotal = amount, GrandTotal = taxable + amount };
            var line = new SalesInvoiceLine
            {
                Id = G(0x91, n), SalesInvoiceId = inv.Id, ProductId = product.Id, Product = product, TaxId = tax.Id, TaxRatePercent = rate, TaxableValue = taxable, TaxAmount = amount, LineTotal = taxable + amount,
                Qty = baseQty, BaseQty = baseQty, HsnCode = hsn, PlaceOfSupply = treatment is null ? null : inter ? PlaceOfSupply.InterState : PlaceOfSupply.IntraState,
            };
            foreach (var t in LineTaxes(gst, rate, taxable, amount, treatment, inter)) { t.Id = G(0x92, n * 10 + line.Taxes.Count + 1); t.SalesInvoiceLineId = line.Id; line.Taxes.Add(t); }
            inv.Lines.Add(line);
            w.Db.SalesInvoices.Add(inv);
        }
        void SaleReturn(Guid branch, DateOnly date, int soldN, Product product, string? hsn, decimal baseQty, decimal taxable, decimal rate, TaxTreatment treatment)
        {
            n++;
            var amount = Math.Round(taxable * rate / 100m, 2);
            var sold = w.Db.SalesInvoices.Local.Single(i => i.Id == G(0x90, soldN));
            var ret = new SalesReturn { Id = G(0x40, n), ReturnNo = $"SR-{n:D3}", SalesInvoiceId = sold.Id, SalesInvoice = sold, BranchId = branch, ReturnDate = date, TaxableTotal = taxable, TaxTotal = amount, Total = taxable + amount };
            var rl = new SalesReturnLine { Id = G(0x41, n), SalesReturnId = ret.Id, SalesInvoiceLineId = sold.Lines.Single().Id, SalesInvoiceLine = sold.Lines.Single(), ProductId = product.Id, Product = product, Qty = baseQty, BaseQty = baseQty, TaxableValue = taxable, TaxAmount = amount };
            foreach (var t in LineTaxes(gst, rate, taxable, amount, treatment, false))
            {
                var rt = new SalesReturnLineTax
                {
                    Id = G(0x42, n * 10 + rl.Taxes.Count + 1), SalesReturnLineId = rl.Id, TaxComponentId = t.TaxComponentId, ComponentCode = t.ComponentCode, Kind = t.Kind, Method = t.Method, RatePercent = t.RatePercent,
                    BaseAmount = t.BaseAmount, TaxAmount = t.TaxAmount, Treatment = t.Treatment,
                };
                rl.Taxes.Add(rt);
            }
            ret.Lines.Add(rl);
            w.Db.SalesReturns.Add(ret);
        }
        void Purchase(Guid branch, DateOnly date, Product product, string? hsn, decimal baseQty, decimal taxable, decimal rate, TaxTreatment treatment)
        {
            n++;
            var amount = Math.Round(taxable * rate / 100m, 2);
            var po = new PurchaseOrder { Id = G(0xa0, 50 + n), PurchaseNo = $"P-{n:D3}", BranchId = branch, PurchaseDate = date, PlaceOfSupplyStateId = gst ? home.Id : emirate.Id };
            var line = new PurchaseOrderLine
            {
                Id = G(0xa1, 50 + n), PurchaseOrderId = po.Id, ProductId = product.Id, Product = product, TaxableValue = taxable, TaxAmount = amount, LineTotal = taxable + amount, Qty = baseQty, BaseQty = baseQty,
                HsnCode = hsn, PlaceOfSupply = PlaceOfSupply.IntraState,
            };
            foreach (var t in LineTaxes(gst, rate, taxable, amount, treatment, false))
            {
                line.Taxes.Add(new PurchaseOrderLineTax
                {
                    Id = G(0xa2, (50 + n) * 10 + line.Taxes.Count + 1), PurchaseOrderLineId = line.Id, TaxComponentId = t.TaxComponentId, ComponentCode = t.ComponentCode, Kind = t.Kind, Method = t.Method,
                    RatePercent = t.RatePercent, BaseAmount = t.BaseAmount, TaxAmount = t.TaxAmount, Treatment = t.Treatment,
                });
            }
            po.Lines.Add(line);
            w.Db.PurchaseOrders.Add(po);
        }

        var main = DefaultTenant.BranchId;
        Sale(main, Sep1, rice, "1006", 10.5m, 1000m, 5m, TaxTreatment.Taxable);                      // S-001
        Sale(main, new DateOnly(2026, 9, 3), rice, "1006", 4.25m, 400m, 5m, TaxTreatment.Taxable);    // S-002 same HSN x unit x rate: merged
        Sale(main, new DateOnly(2026, 9, 4), pen, "9608", 20m, 500m, 18m, TaxTreatment.Taxable, inter: true); // S-003
        Sale(main, new DateOnly(2026, 9, 5), pen, null, 2m, 100m, 0m, TaxTreatment.ZeroRated);        // S-004 no HSN
        Sale(main, new DateOnly(2026, 9, 6), pen, "9608", 1m, 50m, 5m, null);                         // S-005 history: unsplit tax
        Sale(main, new DateOnly(2026, 9, 7), rice, "1006", 9m, 900m, 5m, TaxTreatment.Taxable, status: SalesStatus.Cancelled); // excluded
        Sale(Blr, new DateOnly(2026, 9, 8), rice, "1006", 2m, 200m, 5m, TaxTreatment.Exempt);         // S-007 (BLR)
        Sale(main, new DateOnly(2026, 10, 2), rice, "1006", 7m, 700m, 5m, TaxTreatment.Taxable);      // outside the period
        SaleReturn(main, new DateOnly(2026, 9, 9), 1, rice, "1006", 0.5m, 50m, 5m, TaxTreatment.Taxable);
        Purchase(main, new DateOnly(2026, 9, 2), rice, "1006", 100m, 3000m, 5m, TaxTreatment.Taxable);
        Purchase(Blr, new DateOnly(2026, 9, 9), pen, "9608", 60m, 600m, 18m, TaxTreatment.Taxable);
        await w.Db.SaveChangesAsync();
        return w;
    }

    private static List<SalesInvoiceLineTax> LineTaxes(bool gst, decimal rate, decimal taxable, decimal amount, TaxTreatment? treatment, bool inter)
    {
        SalesInvoiceLineTax T(int component, string code, TaxComponentKind kind, decimal pct, decimal tax) => new()
        {
            TaxComponentId = treatment is null ? null : G(0x12, component), ComponentCode = code, Kind = kind, Method = TaxCalculationMethod.Percent, RatePercent = pct, BaseAmount = taxable, TaxAmount = tax, Treatment = treatment,
        };
        if (treatment is null) return [T(0, $"GST {rate}%", TaxComponentKind.Other, rate, amount)];
        if (!gst) return [T(4, "VAT", TaxComponentKind.Vat, rate, amount)];
        return inter ? [T(3, "IGST", TaxComponentKind.Igst, rate, amount)] : [T(1, "CGST", TaxComponentKind.Cgst, rate / 2, amount / 2), T(2, "SGST", TaxComponentKind.Sgst, rate / 2, amount / 2)];
    }

    [Fact]
    public async Task HsnSummary_SalesAllBranches_MatchesTheGolden()
    {
        var w = await SeedTaxAsync("IN");
        await AssertGoldenAsync("hsn-summary-sales", Ok(await Tax(w.Db).HsnSummary(Sep1, Sep30, HsnDirection.Sales, null, default)));
    }

    [Fact]
    public async Task HsnSummary_PurchasesAndBranch_MatchTheGolden()
    {
        var w = await SeedTaxAsync("IN");
        await AssertGoldenAsync("hsn-summary-purchases", Ok(await Tax(w.Db).HsnSummary(Sep1, Sep30, HsnDirection.Purchases, null, default)));
        await AssertGoldenAsync("hsn-summary-branch", Ok(await Tax(w.Db).HsnSummary(Sep1, Sep30, HsnDirection.Sales, Blr, default)));
    }

    [Fact]
    public async Task VatSummary_AllBranchesAndBranch_MatchTheGolden()
    {
        var w = await SeedTaxAsync("AE");
        await AssertGoldenAsync("vat-summary-all", Ok(await Tax(w.Db).VatSummary(Sep1, Sep30, null, default)));
        await AssertGoldenAsync("vat-summary-branch", Ok(await Tax(w.Db).VatSummary(Sep1, Sep30, Blr, default)));
    }
}
