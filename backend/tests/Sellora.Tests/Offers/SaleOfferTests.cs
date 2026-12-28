using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Domain.Printing;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Infrastructure.Services.Printing;
using Sellora.Infrastructure.Services.Printing.Builders;
using Sellora.Infrastructure.Services.Printing.Pdf;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Offers;

/// <summary>
/// R5a: offers on real sales (AC1-AC9, AC15-AC24). <see cref="World.SellAsync"/> previews first, saves with the previewed total and compares every figure, so each test also proves AC24.
/// Prices are tax-exclusive unless stated. The clock is Monday 2026-12-28 14:00 in India.
/// </summary>
public class SaleOfferTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At { get; set; } = new(2026, 12, 28, 8, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed record Item(Product Product, ProductUnit Pc, ProductUnit? Bag);

    private sealed class World(SelloraDbContext db, Guid userId, Customer customer, Supplier supplier, ProductCategory snacks, Unit piece, Unit bag)
    {
        private int _seq;
        public SelloraDbContext Db => db;
        public Guid UserId => userId;
        public Clock Clock { get; } = new();
        public ProductCategory Snacks => snacks;
        public SalesService Sales => new(db, new FakeEffectivePermissions("Sales.Create", "Sales.BillDiscount"), null, new BusinessClock(db, Clock));
        private SalePreviewService Previews(params string[] codes) => new(db, new TaxResolver(db), new FakeEffectivePermissions(codes), new BusinessClock(db, Clock));

        /// <summary>A product in Snacks, sold by piece (and by a bag of 5), with one batch of 100 pieces at <paramref name="cost"/>.</summary>
        public async Task<Item> ItemAsync(decimal price, decimal cost = 1m, decimal? bagPrice = null, bool? includesTax = null, decimal? mrp = null, bool category = true)
        {
            ProductUnitInputItem[] rows = bagPrice is null
                ? [new(null, piece.Id, null, null, null, null, true, true, false, false, true, null)]
                : [new(null, piece.Id, null, null, null, null, true, true, false, false, true, null), new(null, bag.Id, piece.Id, 5m, null, null, true, true, false, false, true, null)];
            var product = await new ProductService(db).CreateProductAsync(new UpsertProductInput($"SKU-{++_seq}", $"Item {_seq}", null, null, piece.Id, 0m, rows));
            var tracked = await db.Products.SingleAsync(p => p.Id == product.Id);
            tracked.CategoryId = category ? snacks.Id : null;
            tracked.PriceIncludesTax = includesTax;
            await db.SaveChangesAsync();
            var units = await db.ProductUnits.AsNoTracking().Where(u => u.ProductId == product.Id).ToListAsync();
            var item = new Item(product, units.Single(u => u.IsBaseUnit), units.SingleOrDefault(u => !u.IsBaseUnit));
            await new PricingService(db).SetPriceAsync(item.Pc.Id, price, userId);
            if (bagPrice is { } b) await new PricingService(db).SetPriceAsync(item.Bag!.Id, b, userId);
            await BuyAsync(item, 100m, cost, mrp);
            return item;
        }

        public Task BuyAsync(Item item, decimal qty, decimal cost, decimal? mrp = null) =>
            new PurchaseService(db, new ExchangeRateService(db)).CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, new DateOnly(2026, 12, 10), null, null, PaymentMethod.Cash, 0,
                [new PurchaseLineInput(item.Product.Id, item.Pc.Id, qty, cost, 0, 0, null, mrp)]), userId);

        public async Task<Offer> OfferAsync(OfferKind kind, decimal value, Action<Offer>? set = null, params OfferTarget[] targets)
        {
            var offer = new Offer
            {
                Id = Guid.NewGuid(), Name = $"Offer {++_seq}", Kind = kind, Value = value, AllBranches = true, Status = OfferStatus.Approved, StartsAt = new(2026, 12, 21), EndsAt = new(2027, 1, 4),
                CreatedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(_seq), CreatedByUserId = userId, UpdatedByUserId = userId, PriceLevels = { new OfferPriceLevel { PriceLevel = PriceLevel.Retail } },
            };
            foreach (var t in targets) offer.Targets.Add(t);
            if (kind is OfferKind.LinePercent or OfferKind.LineAmount && targets.Length == 0) offer.Targets.Add(new OfferTarget { Id = Guid.NewGuid(), TargetType = OfferTargetType.Category, CategoryId = snacks.Id });
            set?.Invoke(offer);
            db.Offers.Add(offer);
            await db.SaveChangesAsync();
            return offer;
        }

        public static OfferTarget On(ProductUnit unit) => new() { Id = Guid.NewGuid(), TargetType = OfferTargetType.Product, ProductId = unit.ProductId, ProductUnitId = unit.Id };

        public static SaleLineInput Line(ProductUnit unit, decimal qty, decimal price, decimal discount = 0m) => new(unit.ProductId, unit.Id, qty, price, discount);

        public CreateSaleInput Input(IReadOnlyList<SaleLineInput> lines, decimal? percent = null, decimal? amount = null, decimal charges = 0m, bool canOverride = true, PriceLevel? level = null, DateOnly? date = null, decimal? expected = null) =>
            new(customer.Id, date ?? Today, PaymentMethod.Cash, 0m, lines, CanOverridePrice: canOverride, BillDiscountPercent: percent, BillDiscountAmount: amount, BillCharges: charges, ExpectedGrandTotal: expected, PriceLevel: level);

        public Task<SalePreview> PreviewAsync(CreateSaleInput i) => Previews(i.CanOverridePrice ? ["Sales.Create", "Sales.PriceOverride"] : ["Sales.Create"]).PreviewAsync(new SalePreviewInput(
            i.CustomerId, i.InvoiceDate, i.Lines.Select(l => new SalePreviewLineInput(l.ProductId, l.ProductUnitId, l.Qty, l.UnitPrice, l.Discount)).ToList(), null, i.PriceLevel,
            i.BillDiscountPercent, i.BillDiscountAmount, i.BillCharges));

        public async Task<SalesInvoice> SellAsync(CreateSaleInput input)
        {
            var preview = await PreviewAsync(input);
            var saved = await Sales.CreateSaleAsync(input with { ExpectedGrandTotal = preview.Tax.Totals.GrandTotal }, userId);

            Assert.Equal((saved.GrandTotal, saved.TaxTotal, saved.DiscountTotal, saved.TaxableTotal!.Value),
                (preview.Tax.Totals.GrandTotal, preview.Tax.Totals.TaxTotal, preview.Tax.Totals.DiscountTotal, preview.Tax.Totals.TaxableTotal));
            Assert.Equal(saved.Lines.Select(l => (l.OfferDiscount > 0 ? l.OfferId : null, l.OfferDiscount, l.BillOfferShare, l.LineTotal)),
                preview.Tax.Lines.Zip(preview.Lines, (t, l) => (l.Offer?.Id, l.Offer?.Amount ?? 0m, t.Calc.BillOfferShare, t.Calc.LineTotal)));
            Assert.Equal((saved.BillOfferId, saved.BillOfferAmount), (preview.BillOffer?.Id, preview.BillOffer?.Amount ?? 0m));
            // The database rules, which the in-memory store does not check.
            Assert.Equal(saved.BillOfferAmount, saved.Lines.Sum(l => l.BillOfferShare));
            Assert.All(saved.Lines, l => Assert.True(l.Discount >= 0 && l.OfferDiscount >= 0 && l.Discount + l.OfferDiscount <= l.Qty * l.UnitPrice));
            return saved;
        }

        public Task<SalesInvoice> SellAsync(params SaleLineInput[] lines) => SellAsync(Input(lines));
    }

    private static async Task<World> SeedAsync(decimal taxRate = 0m)
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = taxRate };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        var customer = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var snacks = new ProductCategory { Id = Guid.NewGuid(), Code = "SNK", Name = "Snacks", CreatedAt = DateTime.UtcNow };
        var (piece, bag) = (TestUnits.Piece(), TestUnits.Box());
        db.AddRange(user.Role, user, tax, inr, new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id }, supplier, customer, snacks, piece, bag);
        await db.SaveChangesAsync();
        await TaxFixtures.UseAsCompanyDefaultAsync(db, tax);
        await TaxFixtures.EnablePurchasesAsync(db);
        return new World(db, user.Id, customer, supplier, snacks, piece, bag);
    }

    private static async Task<string> FieldAsync(Func<Task> action) => Assert.Single((await Assert.ThrowsAsync<DomainValidationException>(action)).Errors).Field;

    // ---- line offers ----

    [Fact] // AC1
    public async Task CategoryPercent_AppliesByItself_WithoutAnyDiscountPermission()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(50m);
        var offer = await w.OfferAsync(OfferKind.LinePercent, 10m);

        var sale = await w.SellAsync(w.Input([World.Line(item.Pc, 2m, 50m)], canOverride: false));

        var line = Assert.Single(sale.Lines);
        Assert.Equal((10m, 0m, 90m, 10m), (line.OfferDiscount, line.Discount, line.TaxableValue, sale.DiscountTotal));
        Assert.Equal((offer.Id, offer.Name, OfferKind.LinePercent, 10m), (line.OfferId!.Value, line.OfferName, line.OfferKind!.Value, line.OfferValue!.Value));
        Assert.False(line.PriceOverridden);
    }

    [Fact] // AC2, E3
    public async Task FlatAmount_BelongsToItsOwnUnit()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(65m, bagPrice: 320m);
        await w.OfferAsync(OfferKind.LineAmount, 10m, null, World.On(item.Bag!));

        var sale = await w.SellAsync(World.Line(item.Bag!, 3m, 320m), World.Line(item.Pc, 2m, 65m));

        Assert.Equal([30m, 0m], sale.Lines.Select(l => l.OfferDiscount));
        Assert.Null(sale.Lines.Last().OfferId);
    }

    [Fact] // AC5, AC6
    public async Task ManualDiscount_ComesAfterTheOffer_IsStoredApart_AndStillNeedsThePermission()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        var cart = w.Input([World.Line(item.Pc, 1m, 100m, 5m)]);

        var line = Assert.Single((await w.SellAsync(cart)).Lines);

        Assert.Equal((10m, 5m, 85m), (line.OfferDiscount, line.Discount, line.TaxableValue));
        Assert.Equal("lines[0].discount", await FieldAsync(() => w.Sales.CreateSaleAsync(cart with { CanOverridePrice = false, ExpectedGrandTotal = 85m }, w.UserId)));
        Assert.Equal("lines[0].discount", await FieldAsync(() => w.PreviewAsync(w.Input([World.Line(item.Pc, 1m, 100m, 95m)])))); // more than the offer leaves
    }

    [Fact] // AC9, BR15
    public async Task TwoOffersOnOneLine_OnlyTheBetterOne_AndTheBestBillOfferOnTop()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        var better = await w.OfferAsync(OfferKind.LineAmount, 12m, null, World.On(item.Pc));
        await w.OfferAsync(OfferKind.BillPercent, 5m, o => o.MinBillAmount = 100m);
        var bill = await w.OfferAsync(OfferKind.BillAmount, 50m, o => o.MinBillAmount = 500m);

        var sale = await w.SellAsync(World.Line(item.Pc, 10m, 100m));

        Assert.Equal((better.Id, 120m), (sale.Lines.Single().OfferId!.Value, sale.Lines.Single().OfferDiscount));
        Assert.Equal((bill.Id, 50m, 830m), (sale.BillOfferId!.Value, sale.BillOfferAmount, sale.GrandTotal)); // 880 left: ₹50 beats 5% = ₹44
        Assert.Equal((bill.Name, 500m), (sale.BillOfferName, sale.BillOfferMinAmount));
    }

    [Fact] // AC20, BR16
    public async Task AnOverriddenPrice_GetsNoLineOffer_ButCountsTowardsTheBillOffer()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        await w.OfferAsync(OfferKind.BillAmount, 5m, o => o.MinBillAmount = 90m);

        var input = w.Input([World.Line(item.Pc, 1m, 90m) with { OverridePrice = true }]);
        var sale = await w.SellAsync(input);

        Assert.Equal((0m, 5m), (sale.Lines.Single().OfferDiscount, sale.BillOfferAmount));
    }

    [Fact] // AC18, E4
    public async Task ALineSplitOverTwoMrps_SharesTheOfferExactly()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(33.33m, mrp: 100m);
        await w.BuyAsync(item, 50m, 1m, 110m);
        await w.OfferAsync(OfferKind.LinePercent, 7m);

        var sale = await w.SellAsync(World.Line(item.Pc, 101m, 33.33m, 1.01m));

        Assert.Equal([100m, 1m], sale.Lines.Select(l => l.Qty));
        Assert.Equal(235.64m, sale.Lines.Sum(l => l.OfferDiscount)); // 7% of 3,366.33
        Assert.Equal(1.01m, sale.Lines.Sum(l => l.Discount));
    }

    // ---- when and for whom ----

    [Fact] // AC7, AC19c, AC21, BR26
    public async Task AnOffer_AppliesOnlyInItsHours_AtItsPriceLevels_AndOnTodaysBills()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        var offer = await w.OfferAsync(OfferKind.LinePercent, 10m, o => (o.WindowStart, o.WindowEnd, o.Weekdays) = (new(17, 0), new(19, 0), 0b0011111));
        var cart = w.Input([World.Line(item.Pc, 1m, 100m)]);
        async Task<decimal> TotalAsync(CreateSaleInput input) => (await w.PreviewAsync(input)).Tax.Totals.GrandTotal;

        Assert.Equal(100m, await TotalAsync(cart));                                              // 14:00
        w.Clock.At = new DateTimeOffset(2026, 12, 28, 11, 30, 0, TimeSpan.Zero);                  // 17:00 in India
        Assert.Equal(90m, await TotalAsync(cart));
        Assert.Equal(100m, await TotalAsync(cart with { PriceLevel = PriceLevel.Wholesale }));
        Assert.Equal(100m, await TotalAsync(cart with { InvoiceDate = Today.AddDays(-1) }));
        Assert.Equal(100m, await TotalAsync(cart with { InvoiceDate = Today.AddDays(1) }));
        Assert.Equal(0m, (await w.SellAsync(cart with { InvoiceDate = Today.AddDays(-1) })).DiscountTotal);

        w.Db.OfferPriceLevels.Add(new OfferPriceLevel { OfferId = offer.Id, PriceLevel = PriceLevel.Wholesale });
        await w.Db.SaveChangesAsync();
        Assert.Equal(90m, await TotalAsync(cart with { PriceLevel = PriceLevel.Wholesale }));
        w.Clock.At = new DateTimeOffset(2026, 12, 28, 13, 30, 0, TimeSpan.Zero);                  // 19:00
        Assert.Equal(100m, await TotalAsync(cart));
    }

    [Theory]
    [InlineData(OfferStatus.Draft)]
    [InlineData(OfferStatus.Paused)]
    [InlineData(OfferStatus.Ended)]
    public async Task OnlyApprovedOffersApply(OfferStatus status)
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 10m, o => o.Status = status);
        Assert.Equal(100m, (await w.SellAsync(World.Line(item.Pc, 1m, 100m))).GrandTotal);
    }

    [Fact]
    public async Task AnotherBranchsOffer_NeverApplies()
    {
        var w = await SeedAsync();
        var other = BranchBuilder.Extra("TSR", "Thrissur");
        w.Db.Branches.Add(other);
        await w.Db.SaveChangesAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 50m, o => (o.BranchId, o.AllBranches) = (other.Id, false));
        await w.OfferAsync(OfferKind.LinePercent, 40m, o => { o.AllBranches = false; o.Branches.Add(new OfferBranch { BranchId = other.Id }); });
        var own = await w.OfferAsync(OfferKind.LinePercent, 5m, o => (o.BranchId, o.AllBranches) = (TestCompany.MainBranchId, false));

        Assert.Equal((own.Id, 95m), ((await w.SellAsync(World.Line(item.Pc, 1m, 100m))) is var s ? s.Lines.Single().OfferId!.Value : default, 95m));
    }

    // ---- bill offers ----

    [Fact] // AC4: the bill including tax decides, to the paisa
    public async Task BillOffer_NeedsTheMinimumIncludingTax_AndThePreviewSaysHowMuchIsMissing()
    {
        var w = await SeedAsync(taxRate: 18m);
        var (item, small) = (await w.ItemAsync(1694.91m), await w.ItemAsync(0.01m));
        var offer = await w.OfferAsync(OfferKind.BillAmount, 100m, o => o.MinBillAmount = 2000m);

        var below = await w.PreviewAsync(w.Input([World.Line(item.Pc, 1m, 1694.91m)])); // 1,694.91 + 305.08
        Assert.Equal((1999.99m, (SalePreviewOffer?)null), (below.Tax.Totals.GrandTotal, below.BillOffer));
        Assert.Equal(new SalePreviewNextOffer(offer.Name, 0.01m), below.NextBillOffer);

        var reached = w.Input([World.Line(item.Pc, 1m, 1694.91m), World.Line(small.Pc, 1m, 0.01m)]);
        Assert.Null((await w.PreviewAsync(reached)).NextBillOffer);
        var sale = await w.SellAsync(reached);
        Assert.Equal((100m, 1594.92m), (sale.BillOfferAmount, sale.TaxableTotal!.Value)); // before tax, as the bill discount
    }

    [Fact] // BR14, BR17, E5
    public async Task ManualBillDiscount_WorksOnWhatTheBillOfferLeaves_AndTheChargesDoNotHelpToReachTheMinimum()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.BillAmount, 100m, o => o.MinBillAmount = 1000m);

        var sale = await w.SellAsync(w.Input([World.Line(item.Pc, 10m, 100m)], percent: 10m, charges: 20m));
        Assert.Equal((100m, 90m, 190m, 830m), (sale.BillOfferAmount, sale.BillDiscountAmount, sale.DiscountTotal, sale.GrandTotal));

        Assert.Equal(1010m, (await w.SellAsync(w.Input([World.Line(item.Pc, 10m, 100m, 10m)], charges: 20m))).GrandTotal); // 990 + 20: under the minimum
    }

    // ---- never below cost ----

    [Fact] // AC19, R5a-D11
    public async Task ALineOffer_StopsAtTheCostOfTheBatchesSold()
    {
        var w = await SeedAsync(taxRate: 5m);
        var item = await w.ItemAsync(180m, cost: 150m);
        await w.OfferAsync(OfferKind.LinePercent, 20m); // 36 each, but only 30 above cost

        var line = Assert.Single((await w.SellAsync(World.Line(item.Pc, 2m, 180m))).Lines);

        Assert.Equal((60m, 300m, 300m), (line.OfferDiscount, line.TaxableValue, line.CostOfGoodsSold));
    }

    [Theory]
    [InlineData(199.99, 150.5555, 3)]
    [InlineData(99, 83.8983, 1)]
    [InlineData(10.05, 8.01, 7)]
    public async Task ATaxInclusivePrice_StopsAtCostBeforeTax_WithinOnePaisa(double price, double cost, int qty)
    {
        var w = await SeedAsync(taxRate: 18m);
        var item = await w.ItemAsync((decimal)price, cost: (decimal)cost, includesTax: true);
        await w.OfferAsync(OfferKind.LinePercent, 90m);

        var line = Assert.Single((await w.SellAsync(World.Line(item.Pc, qty, (decimal)price))).Lines);

        Assert.InRange(line.TaxableValue - line.CostOfGoodsSold, 0m, 0.02m);
    }

    [Fact] // AC19 second half: the message must not name the cost
    public async Task AManualDiscountBelowCost_OnALineWithAnOffer_IsRefusedWithoutShowingTheCost()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(180m, cost: 151.23m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        var cart = w.Input([World.Line(item.Pc, 1m, 180m, 11m)]); // 162 - 11 = 151

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.PreviewAsync(cart));
        Assert.Equal("lines[0].discount", Assert.Single(ex.Errors).Field);
        Assert.DoesNotContain("151", ex.Errors[0].Message);
        Assert.Equal("lines[0].discount", await FieldAsync(() => w.Sales.CreateSaleAsync(cart, w.UserId)));
        await w.SellAsync(World.Line(item.Pc, 1m, 180m, 10.77m)); // exactly at cost
    }

    [Theory] // BR19: without the price permission a changed price or discount shows no offers and no refusal, so trying values never tells where the cost is
    [InlineData(180, 11)]
    [InlineData(180, 1)]
    [InlineData(155, 0)]
    public async Task ThePreview_OfACashierWhoMayNotChangePrices_CannotBeUsedToFindTheCost(double price, double discount)
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(180m, cost: 151.23m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        await w.OfferAsync(OfferKind.BillPercent, 50m, o => o.MinBillAmount = 1m);

        var preview = await w.PreviewAsync(w.Input([World.Line(item.Pc, 1m, (decimal)price, (decimal)discount)], canOverride: false));
        Assert.Equal((null, null, (decimal)(price - discount)), (preview.Lines[0].Offer, preview.BillOffer, preview.Tax.Totals.GrandTotal));

        var normal = await w.PreviewAsync(w.Input([World.Line(item.Pc, 1m, 180m)], canOverride: false));
        Assert.Equal(18m, normal.Lines[0].Offer!.Amount); // the normal cart is unchanged
    }

    [Fact]
    public async Task TheNextBillOffer_IsNamedOnlyWhenItGivesMoreThanTheOneOnTheBill()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(600m);
        await w.OfferAsync(OfferKind.BillAmount, 100m, o => o.MinBillAmount = 500m);
        await w.OfferAsync(OfferKind.BillAmount, 50m, o => o.MinBillAmount = 1000m);
        Assert.Null((await w.PreviewAsync(w.Input([World.Line(item.Pc, 1m, 600m)]))).NextBillOffer);

        var better = await w.OfferAsync(OfferKind.BillPercent, 10m, o => o.MinBillAmount = 2000m);
        Assert.Equal(new SalePreviewNextOffer(better.Name, 1400m), (await w.PreviewAsync(w.Input([World.Line(item.Pc, 1m, 600m)]))).NextBillOffer);
    }

    [Fact] // AC19b
    public async Task AnOfferAllowedBelowCost_AppliesInFull()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(180m, cost: 150m);
        await w.OfferAsync(OfferKind.LinePercent, 50m, o => o.AllowBelowCost = true);
        Assert.Equal(90m, (await w.SellAsync(World.Line(item.Pc, 1m, 180m))).GrandTotal);
    }

    [Fact] // E11
    public async Task ALineAlreadyBelowCost_GetsNoOffer_AndCanStillBeSold()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m, cost: 120m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        Assert.Equal((0m, 95m), ((await w.SellAsync(World.Line(item.Pc, 1m, 100m, 5m))) is var s ? s.Lines.Single().OfferDiscount : -1m, 95m));
    }

    [Fact] // R5a-D10
    public async Task ABillOffer_IsCheckedOnTheWholeBill_NotPerLine()
    {
        var w = await SeedAsync();
        var (clearance, normal) = (await w.ItemAsync(100m, cost: 120m, category: false), await w.ItemAsync(1000m, cost: 900m, category: false));
        await w.OfferAsync(OfferKind.BillAmount, 100m, o => o.MinBillAmount = 1000m);

        var sale = await w.SellAsync(World.Line(clearance.Pc, 1m, 100m), World.Line(normal.Pc, 1m, 1000m)); // cost 1,020, price 1,100

        Assert.Equal((80m, 1020m), (sale.BillOfferAmount, sale.GrandTotal)); // reduced from 100 to stay at the bill's cost
        Assert.Equal("billDiscountAmount", await FieldAsync(() => w.PreviewAsync(w.Input([World.Line(clearance.Pc, 1m, 100m), World.Line(normal.Pc, 1m, 1000m)], amount: 0.01m))));
    }

    // ---- saving ----

    [Fact] // AC15, BR22
    public async Task AnOfferThatEndedSinceThePreview_RefusesTheSave_WithTheNewTotal_AndNothingHappens()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 10m, o => o.EndsAt = new(2026, 12, 28, 14, 1, 0));
        var cart = w.Input([World.Line(item.Pc, 1m, 100m)]);
        var shown = (await w.PreviewAsync(cart)).Tax.Totals.GrandTotal;
        w.Clock.At = w.Clock.At.AddMinutes(1);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Sales.CreateSaleAsync(cart with { ExpectedGrandTotal = shown }, w.UserId));

        Assert.Equal((90m, "expectedGrandTotal", "The total is now 100.00."), (shown, ex.Errors.Single().Field, ex.Errors.Single().Message));
        Assert.Equal(100m, (await w.Db.StockItems.AsNoTracking().SingleAsync()).QuantityOnHand);
        Assert.False(await w.Db.SalesInvoices.AsNoTracking().AnyAsync());
    }

    [Fact]
    public async Task AClientThatDoesNotSendTheTotal_CannotSaveABillWithOffers()
    {
        var w = await SeedAsync();
        var item = await w.ItemAsync(100m);
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        Assert.Equal("expectedGrandTotal", await FieldAsync(() => w.Sales.CreateSaleAsync(w.Input([World.Line(item.Pc, 1m, 100m)]), w.UserId)));
    }

    [Fact] // AC16, AC17, BR23, BR24
    public async Task Returns_CreditTheDiscountedValue_ToTheLastPaisa_EvenAfterTheOfferChanged()
    {
        var w = await SeedAsync(taxRate: 18m);
        var item = await w.ItemAsync(33.33m);
        var offer = await w.OfferAsync(OfferKind.LinePercent, 7m);
        await w.OfferAsync(OfferKind.BillAmount, 10m, o => o.MinBillAmount = 100m);
        var sale = await w.SellAsync(World.Line(item.Pc, 7m, 33.33m));
        var line = sale.Lines.Single();
        var before = await PrintAsync(w, sale.Id);
        (offer.Name, offer.Value, offer.Status) = ("Renamed", 50m, OfferStatus.Ended);
        await w.Db.SaveChangesAsync();

        var first = await w.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, Today, null, [new SaleReturnLineInput(line.Id, null, 3m)]), w.UserId);
        var rest = await w.Sales.CreateReturnAsync(new CreateSaleReturnInput(sale.Id, Today, null, [new SaleReturnLineInput(line.Id, null, 4m)]), w.UserId);

        Assert.Equal(Math.Round(line.TaxableValue * 3m / 7m, 2, MidpointRounding.AwayFromZero), first.TaxableTotal);
        Assert.Equal((line.TaxableValue, line.TaxAmount, sale.GrandTotal), (first.TaxableTotal + rest.TaxableTotal, first.TaxTotal + rest.TaxTotal, first.Total + rest.Total));
        var after = await PrintAsync(w, sale.Id);
        Assert.Equal((before.Lines.Single().Offer, before.Totals.BillOffer, before.Totals.YouSaved), (after.Lines.Single().Offer, after.Totals.BillOffer, after.Totals.YouSaved));
    }

    // ---- print (AC22) ----

    private static async Task<PrintDocumentDto> PrintAsync(World w, Guid invoiceId, PrintFormat format = PrintFormat.A4) =>
        (await new PrintService(w.Db, new FakeEffectivePermissions("Sales.View"), new PrintSettingsResolver(w.Db), [new SalesInvoicePrintBuilder(w.Db)], new PrintPdfRenderer())
            .PrintAsync(PrintDocumentType.SalesInvoice, invoiceId, new PrintInput(format, null, true), w.UserId))!;

    [Fact]
    public async Task Print_ShowsBothOffers_AndYouSavedCountsEachRupeeOnce()
    {
        var w = await SeedAsync();
        w.Db.PrintSettings.Add(new PrintSettings { Id = Guid.NewGuid(), CompanyId = TestCompany.DefaultId, ShowYouSaved = true });
        await w.Db.SaveChangesAsync();
        var (plain, withMrp) = (await w.ItemAsync(100m), await w.ItemAsync(100m, mrp: 110m));
        await w.OfferAsync(OfferKind.LinePercent, 10m);
        await w.OfferAsync(OfferKind.BillAmount, 30m, o => o.MinBillAmount = 100m);
        var sale = await w.SellAsync(World.Line(plain.Pc, 1m, 100m), World.Line(withMrp.Pc, 1m, 100m));

        var doc = await PrintAsync(w, sale.Id);

        Assert.Equal([10m, 10m], doc.Lines.Select(l => l.Offer!.Amount));
        Assert.Equal([10m, 10m], doc.Lines.Select(l => l.Discount));
        Assert.Equal(new PrintOfferDto(sale.BillOfferName!, 30m), doc.Totals.BillOffer);
        Assert.Equal(60m, doc.Totals.YouSaved); // 10 offer + (110 - 90) under the MRP + 30 on the bill
        foreach (var format in new[] { PrintFormat.T80, PrintFormat.T112, PrintFormat.A4, PrintFormat.A5 })
        {
            // Every column at once, with an HSN code: A5 has the least room (its PDF could not be laid out with the MRP and discount columns before R5a).
            var wide = await PrintAsync(w, sale.Id, format);
            wide = wide with { Lines = wide.Lines.Select(l => l with { Name = "Banana Chips Family Pack 500 g", Hsn = "20081990", Rate = 12345.67m, LineTotal = 123456.78m }).ToList(), Columns = new PrintColumnsDto(true, true, true, true) };
            Assert.NotEmpty(new PrintPdfRenderer().Render(wide, null));
        }
    }

    // ---- everything together (AC24): the helper compares preview and save on carts nobody chose by hand ----

    [Fact]
    public async Task RandomCarts_PreviewAndSaveAgree_AndNoOfferTakesTheBillBelowCost()
    {
        var random = new Random(20261228);
        var w = await SeedAsync(taxRate: 18m);
        var items = new List<(Item Item, decimal Price)>();
        for (var i = 0; i < 6; i++)
        {
            var price = random.Next(1000, 30000) / 100m;
            var item = await w.ItemAsync(price, cost: Math.Round(price * random.Next(50, 80) / 100m, 4), includesTax: i % 2 == 0, mrp: i % 3 == 0 ? price * 2m : null);
            if (i % 3 == 0) await w.BuyAsync(item, 200m, Math.Round(price * 0.6m, 4), price * 2.5m);
            items.Add((item, price));
        }
        await w.OfferAsync(OfferKind.LinePercent, 12.5m, o => o.MaxDiscount = 75m);
        await w.OfferAsync(OfferKind.LineAmount, 40m, null, World.On(items[1].Item.Pc));
        await w.OfferAsync(OfferKind.LinePercent, 60m, null, World.On(items[2].Item.Pc));
        await w.OfferAsync(OfferKind.BillPercent, 35m, o => o.MinBillAmount = 500m);
        await w.OfferAsync(OfferKind.BillAmount, 100m, o => o.MinBillAmount = 300m);

        for (var round = 0; round < 25; round++)
        {
            var lines = items.Where(_ => random.Next(3) > 0).Select(i => World.Line(i.Item.Pc, random.Next(1, 7), i.Price)).ToList();
            if (lines.Count == 0) continue;
            var sale = await w.SellAsync(w.Input(lines, charges: random.Next(0, 3) * 7.35m));
            Assert.True(sale.TaxableTotal - sale.BillCharges >= Math.Round(sale.Lines.Sum(l => l.CostOfGoodsSold), 2) - 0.01m, $"round {round}: {sale.TaxableTotal} is below cost");
        }
    }
}
