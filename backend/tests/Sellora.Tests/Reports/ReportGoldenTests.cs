using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Controllers;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TaxProfiles;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Reports;

/// <summary>
/// Characterization (golden JSON) tests for the five P4a report endpoints, captured BEFORE their queries move behind a shared report source
/// (docs/features/print-documents.md, "P4 design", PD-D49 / AC45): the screen JSON must stay byte-identical. Every entity has a fixed id and every
/// date is a literal; none of these endpoints reads the clock, so the output is deterministic. Create or refresh the files with <c>WRITE_GOLDEN=1</c>
/// (only missing files are written; delete one to recreate it). Compared after <c>ReplaceLineEndings</c>.
/// </summary>
public class ReportGoldenTests
{
    private static Guid G(int block, int n) => new($"{block:x8}-0000-4000-8000-{n:D12}");

    private static readonly Guid Blr = G(0xb0, 1);
    private static readonly DateOnly Sep1 = new(2026, 9, 1);
    private static readonly DateOnly Sep30 = new(2026, 9, 30);

    // ------------------------------------------------------------------ golden plumbing

    private static string GoldenPath(string name, [CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Golden", name + ".json");

    private static async Task AssertGoldenAsync(string name, object? value)
    {
        // The API's configuration: AddControllers().AddJsonOptions(JsonStringEnumConverter) over the web defaults (camelCase); indented here for readable diffs.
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

    // ------------------------------------------------------------------ sales / profit / customer-outstanding world

    private sealed record SalesWorld(SelloraDbContext Db, Customer Walk, Customer Kavitha, Customer Mumbai);

    private static SalesLine Line(int no, decimal taxable, decimal cogs, params (TaxComponentKind Kind, bool Component, decimal Tax)[] taxes)
    {
        var id = G(0x21, no);
        var line = new SalesInvoiceLine { Id = id, ProductId = G(0x10, 1), TaxId = G(0x11, 1), Qty = 1m, BaseQty = 1m, TaxableValue = taxable, TaxAmount = taxes.Sum(t => t.Tax), LineTotal = taxable + taxes.Sum(t => t.Tax), CostOfGoodsSold = cogs };
        var n = 0;
        foreach (var (kind, component, tax) in taxes)
        {
            line.Taxes.Add(new SalesInvoiceLineTax
            {
                Id = G(0x22, no * 10 + ++n), SalesInvoiceLineId = id, TaxComponentId = component ? G(0x12, (int)kind + 1) : null,
                ComponentCode = kind.ToString(), Kind = kind, Method = TaxCalculationMethod.Percent, RatePercent = 2.5m, BaseAmount = taxable, TaxAmount = tax,
                Treatment = component ? TaxTreatment.Taxable : null,
            });
        }
        return new SalesLine(line);
    }

    private sealed record SalesLine(SalesInvoiceLine Value);

    private static SalesInvoice Invoice(int n, string no, DateOnly date, Guid branch, Customer customer, PaymentMethod method, SalesStatus status,
        decimal subtotal, decimal tax, decimal discount, decimal grand, decimal paid, decimal returned, decimal? taxable, SalesLine line)
    {
        var invoice = new SalesInvoice
        {
            Id = G(0x20, n), InvoiceNo = no, InvoiceDate = date, BranchId = branch, StockLocationId = DefaultTenant.MainStoreLocationId, CustomerId = customer.Id, Customer = customer,
            PaymentMethod = method, Status = status, Subtotal = subtotal, TaxTotal = tax, DiscountTotal = discount, GrandTotal = grand, PaidAmount = paid, ReturnedAmount = returned,
            TaxableTotal = taxable, CreatedByUserId = G(0x01, 1), CreatedAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero),
        };
        line.Value.SalesInvoiceId = invoice.Id;
        invoice.Lines.Add(line.Value);
        return invoice;
    }

    /// <summary>
    /// Five invoices over two branches and three customers: a clean paid sale, a part-paid sale with a return, a legacy (no taxable snapshot, legacy tax row) sale in BLR,
    /// a cancelled sale whose payment became customer credit, and an overpaid BLR sale.
    /// </summary>
    private static async Task<SalesWorld> SeedSalesAsync()
    {
        var db = TestDb.NewInMemory();
        db.Branches.Add(new Branch { Id = Blr, CompanyId = DefaultTenant.CompanyId, Code = "BLR", Name = "Bengaluru", IsActive = true });
        var walk = new Customer { Id = G(0x30, 1), Name = "Walk-in Customer", IsWalkIn = true };
        var kavitha = new Customer { Id = G(0x30, 2), Name = "Kavitha Stores" };
        var mumbai = new Customer { Id = G(0x30, 3), Name = "Mumbai Traders" };
        db.AddRange(walk, kavitha, mumbai);

        var main = DefaultTenant.BranchId;
        var i1 = Invoice(1, "INV-0001", Sep1, main, kavitha, PaymentMethod.Cash, SalesStatus.Completed, 1000m, 50m, 0m, 1050m, 1050m, 0m, 1000m,
            Line(1, 1000m, 600m, (TaxComponentKind.Cgst, true, 25m), (TaxComponentKind.Sgst, true, 25m)));
        var i2 = Invoice(2, "INV-0002", new DateOnly(2026, 9, 5), main, mumbai, PaymentMethod.Upi, SalesStatus.Completed, 2000m, 100m, 0m, 2100m, 500m, 210m, 2000m,
            Line(2, 2000m, 1200m, (TaxComponentKind.Igst, true, 100m)));
        var i3 = Invoice(3, "INV-0003", new DateOnly(2026, 9, 5), Blr, walk, PaymentMethod.Cash, SalesStatus.Completed, 500m, 25m, 0m, 525m, 525m, 0m, null,
            Line(3, 500m, 300m, (TaxComponentKind.Other, false, 25m)));
        var i4 = Invoice(4, "INV-0004", new DateOnly(2026, 9, 10), main, kavitha, PaymentMethod.Card, SalesStatus.Cancelled, 300m, 0m, 0m, 300m, 300m, 0m, 300m,
            Line(4, 300m, 180m));
        var i5 = Invoice(5, "INV-0005", new DateOnly(2026, 9, 12), Blr, kavitha, PaymentMethod.Upi, SalesStatus.Completed, 760m, 40m, 0m, 800m, 1000m, 0m, 760m,
            Line(5, 760m, 450m, (TaxComponentKind.Cgst, true, 20m), (TaxComponentKind.Sgst, true, 20m)));
        db.SalesInvoices.AddRange(i1, i2, i3, i4, i5);

        var ret = new SalesReturn
        {
            Id = G(0x40, 1), ReturnNo = "SR-0001", SalesInvoiceId = i2.Id, SalesInvoice = i2, BranchId = main, StockLocationId = DefaultTenant.MainStoreLocationId, ReturnDate = new DateOnly(2026, 9, 7),
            TaxableTotal = 200m, TaxTotal = 10m, Total = 210m, CreatedByUserId = G(0x01, 1),
        };
        ret.Lines.Add(new SalesReturnLine { Id = G(0x41, 1), SalesReturnId = ret.Id, SalesInvoiceLineId = G(0x21, 2), ProductId = G(0x10, 1), Qty = 1m, BaseQty = 1m, TaxableValue = 200m, CostRestored = 120m });
        db.SalesReturns.Add(ret);
        await db.SaveChangesAsync();
        return new SalesWorld(db, walk, kavitha, mumbai);
    }

    private static ReportsController Reports(SelloraDbContext db, params string[] permissions) => WithHttp(new ReportsController(db, new FakeEffectivePermissions(permissions)));

    [Fact]
    public async Task Sales_Page1OfAll_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Reports(w.Db, "Reports.Sales").Sales(null, null, null, null, page: 1, pageSize: 2, branchId: null, ct: default);
        await AssertGoldenAsync("sales-all-p1", Ok(r));
    }

    [Fact]
    public async Task Sales_Page2OfAll_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Reports(w.Db, "Reports.Sales").Sales(null, null, null, null, page: 2, pageSize: 2, branchId: null, ct: default);
        await AssertGoldenAsync("sales-all-p2", Ok(r));
    }

    [Fact]
    public async Task Sales_BranchAndDateRangeAndPaymentMethod_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Reports(w.Db, "Reports.Sales").Sales("kavitha", PaymentMethod.Upi, Sep1, Sep30, page: 1, pageSize: 20, branchId: Blr, ct: default);
        await AssertGoldenAsync("sales-branch-filtered", Ok(r));
    }

    [Fact]
    public async Task ProfitSummary_AllBranches_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Reports(w.Db, "Reports.Profit").ProfitSummary(Sep1, Sep30, null, default);
        await AssertGoldenAsync("profit-all", Ok(r));
    }

    [Fact]
    public async Task ProfitSummary_BranchAndDateRange_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Reports(w.Db, "Reports.Profit").ProfitSummary(new DateOnly(2026, 9, 2), new DateOnly(2026, 9, 6), DefaultTenant.BranchId, default);
        await AssertGoldenAsync("profit-main-sep2-6", Ok(r));
    }

    private static AccountsReportsController Outstanding(SelloraDbContext db)
    {
        // the report names the base currency; one row is enough
        if (!db.Currencies.Any())
        {
            var inr = new Currency { Id = G(0x50, 1), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
            db.Currencies.Add(inr);
            db.BusinessSettings.Add(new BusinessSettings { Id = G(0x50, 2), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id });
            db.SaveChanges();
        }
        return WithHttp(new AccountsReportsController(db, new FakeEffectivePermissions("Reports.Accounts")));
    }

    [Fact]
    public async Task CustomerOutstanding_Page1OfAll_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Outstanding(w.Db).CustomerOutstanding(null, false, null, null, page: 1, pageSize: 2, ct: default);
        await AssertGoldenAsync("customer-outstanding-all-p1", Ok(r));
    }

    [Fact]
    public async Task CustomerOutstanding_Page2OfAll_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Outstanding(w.Db).CustomerOutstanding(null, false, null, null, page: 2, pageSize: 2, ct: default);
        await AssertGoldenAsync("customer-outstanding-all-p2", Ok(r));
    }

    [Fact]
    public async Task CustomerOutstanding_OnlyOutstandingInDateRange_MatchesTheGolden()
    {
        var w = await SeedSalesAsync();
        var r = await Outstanding(w.Db).CustomerOutstanding("a", true, Sep1, new DateOnly(2026, 9, 6), page: 1, pageSize: 20, ct: default);
        await AssertGoldenAsync("customer-outstanding-only-outstanding", Ok(r));
    }

    // ------------------------------------------------------------------ current-stock

    private static ProductUnit Row(Product p, Unit unit, Guid id, bool isBase, ProductUnit? inner, decimal innerQty, decimal factor, short order) => new()
    {
        Id = id, ProductId = p.Id, Product = p, UnitId = unit.Id, Unit = unit, IsBaseUnit = isBase, InnerProductUnitId = inner?.Id, InnerQuantity = innerQty,
        ConversionFactorToBase = factor, SortOrder = order,
    };

    private static Unit FixedUnit(Unit u, int n) { u.Id = G(0x60, n); return u; }

    /// <summary>Oil (3 l, low), Pen (122 pc: box of 10, carton of 100), Rice (50 kg, bag of 25, priced) and Salt (no stock row), all in the Main store; one more Pen row in BLR is not seeded (single location).</summary>
    private static async Task<SelloraDbContext> SeedStockAsync()
    {
        var db = TestDb.NewInMemory();
        var (kg, litre, piece, box, carton, bag) = (FixedUnit(TestUnits.Kilogram(), 1), FixedUnit(TestUnits.Litre(), 2), FixedUnit(TestUnits.Piece(), 3),
            FixedUnit(TestUnits.Box(), 4), FixedUnit(TestUnits.FullCarton(), 5), FixedUnit(TestUnits.Bag(), 6));
        var tax = new Tax { Id = G(0x11, 1), Name = "GST 5%", RatePercent = 5m };
        db.AddRange(kg, litre, piece, box, carton, bag, tax);

        Product P(int n, string sku, string name, Unit baseUnit, decimal reorder, string category) => new()
        {
            Id = G(0x70, n), Sku = sku, Name = name, BaseUnitId = baseUnit.Id, BaseUnit = baseUnit, TaxId = tax.Id, Tax = tax, ReorderLevel = reorder, Category = category,
        };
        var oil = P(1, "OIL", "Oil", litre, 5m, "Grocery");
        var pen = P(2, "PEN", "Pen", piece, 20m, "Stationery");
        var rice = P(3, "RICE", "Rice", kg, 10m, "Grocery");
        var salt = P(4, "SALT", "Salt", kg, 5m, "Grocery");

        var oilBase = Row(oil, litre, G(0x71, 1), true, null, 1m, 1m, 0);
        var penBase = Row(pen, piece, G(0x71, 2), true, null, 1m, 1m, 0);
        var penBox = Row(pen, box, G(0x71, 3), false, penBase, 10m, 10m, 1);
        var penCarton = Row(pen, carton, G(0x71, 4), false, penBox, 10m, 100m, 2);
        var riceBase = Row(rice, kg, G(0x71, 5), true, null, 1m, 1m, 0);
        var riceBag = Row(rice, bag, G(0x71, 6), false, riceBase, 25m, 25m, 1);
        var saltBase = Row(salt, kg, G(0x71, 7), true, null, 1m, 1m, 0);
        db.AddRange(oil, pen, rice, salt, oilBase, penBase, penBox, penCarton, riceBase, riceBag, saltBase);

        var store = DefaultTenant.MainStoreLocationId;
        db.StockItems.AddRange(
            new StockItem { StockLocationId = store, ProductId = oil.Id, QuantityOnHand = 3m, AverageCost = 100m },
            new StockItem { StockLocationId = store, ProductId = pen.Id, QuantityOnHand = 122m, AverageCost = 2.5m },
            new StockItem { StockLocationId = store, ProductId = rice.Id, QuantityOnHand = 50.5m, AverageCost = 40m });
        // Pen: Box and Piece priced, Rice: only the Bag is priced (finest priced unit anchors the per-kg rate); Oil and Salt unpriced.
        db.SellingPrices.AddRange(
            new SellingPrice { Id = G(0x72, 1), ProductUnitId = penBase.Id, Price = 3m, CreatedByUserId = G(0x01, 1), EffectiveFrom = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero) },
            new SellingPrice { Id = G(0x72, 2), ProductUnitId = penBox.Id, Price = 28m, CreatedByUserId = G(0x01, 1), EffectiveFrom = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero) },
            new SellingPrice { Id = G(0x72, 3), ProductUnitId = riceBag.Id, Price = 1500m, CreatedByUserId = G(0x01, 1), EffectiveFrom = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero) });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task CurrentStock_Page1OfAll_MatchesTheGolden()
    {
        var db = await SeedStockAsync();
        var r = await Reports(db, "Inventory.View", "Reports.Stock").CurrentStock(null, null, null, page: 1, pageSize: 2, ct: default);
        await AssertGoldenAsync("current-stock-all-p1", Ok(r));
    }

    [Fact]
    public async Task CurrentStock_Page2OfAll_MatchesTheGolden()
    {
        var db = await SeedStockAsync();
        var r = await Reports(db, "Inventory.View", "Reports.Stock").CurrentStock(null, null, null, page: 2, pageSize: 2, ct: default);
        await AssertGoldenAsync("current-stock-all-p2", Ok(r));
    }

    [Fact]
    public async Task CurrentStock_StatusAndCategoryFilter_MatchesTheGolden()
    {
        var db = await SeedStockAsync();
        var r = await Reports(db, "Inventory.View", "Reports.Stock").CurrentStock(null, "Grocery", Sellora.Domain.Stock.StockStatus.Normal, page: 1, pageSize: 20, stockLocationId: DefaultTenant.MainStoreLocationId, ct: default);
        await AssertGoldenAsync("current-stock-location-normal", Ok(r));
    }

    // ------------------------------------------------------------------ gst-summary

    private static async Task<TaxWorld> SeedGstAsync()
    {
        var w = await TaxWorld.CreateAsync("IN", seed: false);
        var ka = new State { Id = G(0x80, 1), CountryId = w.India.Id, Code = "KA", Name = "Karnataka", Kind = StateKind.State, GstStateCode = "29" };
        var mh = new State { Id = G(0x80, 2), CountryId = w.India.Id, Code = "MH", Name = "Maharashtra", Kind = StateKind.State, GstStateCode = "27" };
        w.Db.States.AddRange(ka, mh);
        w.Settings.StateId = ka.Id;
        w.Settings.Gstin = "29COMPANY0000Z1";
        w.Db.Branches.Add(new Branch { Id = Blr, CompanyId = DefaultTenant.CompanyId, Code = "BLR", Name = "Bengaluru", IsActive = true, Gstin = "29AABCS1234A1Z5" });

        var n = 0;
        void Sale(Guid branch, DateOnly date, Guid? state, PlaceOfSupply? place, decimal taxable, decimal rate, SalesStatus status = SalesStatus.Completed, bool legacy = false)
        {
            n++;
            var inv = new SalesInvoice
            {
                Id = G(0x90, n), InvoiceNo = $"S-{n:D3}", BranchId = branch, InvoiceDate = date, PlaceOfSupplyStateId = state, Status = status,
                TaxTotal = Math.Round(taxable * rate / 100m, 2), GrandTotal = taxable + Math.Round(taxable * rate / 100m, 2),
            };
            var tax = Math.Round(taxable * rate / 100m, 2);
            var line = new SalesInvoiceLine { Id = G(0x91, n), SalesInvoiceId = inv.Id, ProductId = G(0x10, 1), TaxId = G(0x11, 1), TaxRatePercent = rate, TaxableValue = taxable, TaxAmount = tax, LineTotal = taxable + tax, Qty = 1m, BaseQty = 1m, PlaceOfSupply = legacy ? null : place };
            if (legacy)
            {
                line.Taxes.Add(new SalesInvoiceLineTax { Id = G(0x92, n * 10), TaxComponentId = null, ComponentCode = $"GST {rate}%", Kind = TaxComponentKind.Other, Method = TaxCalculationMethod.Percent, RatePercent = rate, BaseAmount = taxable, TaxAmount = tax });
            }
            else if (place == PlaceOfSupply.IntraState)
            {
                line.Taxes.Add(new SalesInvoiceLineTax { Id = G(0x92, n * 10 + 1), TaxComponentId = G(0x12, 1), ComponentCode = "CGST", Kind = TaxComponentKind.Cgst, Method = TaxCalculationMethod.Percent, RatePercent = rate / 2, BaseAmount = taxable, TaxAmount = tax / 2, Treatment = TaxTreatment.Taxable });
                line.Taxes.Add(new SalesInvoiceLineTax { Id = G(0x92, n * 10 + 2), TaxComponentId = G(0x12, 2), ComponentCode = "SGST", Kind = TaxComponentKind.Sgst, Method = TaxCalculationMethod.Percent, RatePercent = rate / 2, BaseAmount = taxable, TaxAmount = tax / 2, Treatment = TaxTreatment.Taxable });
            }
            else
            {
                line.Taxes.Add(new SalesInvoiceLineTax { Id = G(0x92, n * 10 + 1), TaxComponentId = G(0x12, 3), ComponentCode = "IGST", Kind = TaxComponentKind.Igst, Method = TaxCalculationMethod.Percent, RatePercent = rate, BaseAmount = taxable, TaxAmount = tax, Treatment = TaxTreatment.Taxable });
            }
            inv.Lines.Add(line);
            w.Db.SalesInvoices.Add(inv);
        }

        void Purchase(Guid branch, DateOnly date, Guid? state, decimal taxable, decimal rate)
        {
            n++;
            var tax = Math.Round(taxable * rate / 100m, 2);
            var po = new PurchaseOrder { Id = G(0xa0, n), PurchaseNo = $"P-{n:D3}", BranchId = branch, PurchaseDate = date, PlaceOfSupplyStateId = state };
            var line = new PurchaseOrderLine { Id = G(0xa1, n), PurchaseOrderId = po.Id, ProductId = G(0x10, 1), TaxableValue = taxable, TaxAmount = tax, LineTotal = taxable + tax, Qty = 1m, BaseQty = 1m, PlaceOfSupply = PlaceOfSupply.IntraState };
            line.Taxes.Add(new PurchaseOrderLineTax { Id = G(0xa2, n * 10 + 1), TaxComponentId = G(0x12, 1), ComponentCode = "CGST", Kind = TaxComponentKind.Cgst, Method = TaxCalculationMethod.Percent, RatePercent = rate / 2, BaseAmount = taxable, TaxAmount = tax / 2, Treatment = TaxTreatment.Taxable });
            line.Taxes.Add(new PurchaseOrderLineTax { Id = G(0xa2, n * 10 + 2), TaxComponentId = G(0x12, 2), ComponentCode = "SGST", Kind = TaxComponentKind.Sgst, Method = TaxCalculationMethod.Percent, RatePercent = rate / 2, BaseAmount = taxable, TaxAmount = tax / 2, Treatment = TaxTreatment.Taxable });
            po.Lines.Add(line);
            w.Db.PurchaseOrders.Add(po);
        }

        var main = DefaultTenant.BranchId;
        Sale(main, Sep1, ka.Id, PlaceOfSupply.IntraState, 1000m, 18m);
        Sale(main, new DateOnly(2026, 9, 3), ka.Id, PlaceOfSupply.IntraState, 500m, 18m);
        Sale(main, new DateOnly(2026, 9, 4), mh.Id, PlaceOfSupply.InterState, 2000m, 12m);
        Sale(main, new DateOnly(2026, 9, 6), ka.Id, null, 100m, 5m, legacy: true);
        Sale(main, new DateOnly(2026, 9, 7), ka.Id, PlaceOfSupply.IntraState, 900m, 18m, status: SalesStatus.Cancelled); // excluded
        Sale(Blr, new DateOnly(2026, 9, 8), ka.Id, PlaceOfSupply.IntraState, 700m, 18m);
        Sale(main, new DateOnly(2026, 10, 2), ka.Id, PlaceOfSupply.IntraState, 400m, 18m); // outside the period
        Purchase(main, new DateOnly(2026, 9, 2), ka.Id, 3000m, 18m);
        Purchase(Blr, new DateOnly(2026, 9, 9), ka.Id, 600m, 18m);
        await w.Db.SaveChangesAsync();
        return w;
    }

    private static TaxReportsController Tax(SelloraDbContext db) => WithHttp(new TaxReportsController(db));

    [Fact]
    public async Task GstSummary_AllBranches_MatchesTheGolden()
    {
        var w = await SeedGstAsync();
        await AssertGoldenAsync("gst-summary-all", Ok(await Tax(w.Db).GstSummary(Sep1, Sep30, null, default)));
    }

    [Fact]
    public async Task GstSummary_BranchFilter_MatchesTheGolden()
    {
        var w = await SeedGstAsync();
        await AssertGoldenAsync("gst-summary-branch", Ok(await Tax(w.Db).GstSummary(Sep1, Sep30, Blr, default)));
    }
}
