using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TaxProfiles;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Margin;

/// <summary>R3c fixture: a tax world (EF InMemory) with a supplier, a walk-in customer, the four seeded charge types and the purchase, sales and landed-cost services.</summary>
internal sealed class MarginFixture
{
    public static readonly DateOnly D = TaxWorld.Today;

    public required TaxWorld W { get; init; }
    public required PurchaseService Purchases { get; init; }
    public required PurchaseCostAdjustmentService Adjustments { get; init; }
    public required SalesService Sales { get; init; }
    public required Guid UserId { get; init; }
    public required Supplier Supplier { get; init; }
    public required Customer Walk { get; init; }
    public SelloraDbContext Db => W.Db;

    public static async Task<MarginFixture> CreateAsync()
    {
        var w = await TaxWorld.CreateAsync();
        var home = new State { Id = Guid.NewGuid(), CountryId = w.India.Id, Code = "KA", Name = "Karnataka", Kind = StateKind.State, GstStateCode = "29" };
        w.Db.States.Add(home);
        w.Settings.StateId = home.Id;
        w.Settings.SellingPricesIncludeTax = false;
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = (await w.Db.Currencies.FirstAsync()).Id, StateId = home.Id };
        var walk = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        var user = TestUsers.Admin();
        w.Db.AddRange(supplier, walk, user.Role, user);
        PurchaseChargeTypeSeeder.AddFor(w.Db, w.CompanyId);
        await w.Db.SaveChangesAsync();
        var perms = new FakeEffectivePermissions("Sales.Create", "Sales.PriceOverride");
        return new MarginFixture
        {
            W = w, UserId = user.Id, Supplier = supplier, Walk = walk,
            Purchases = new PurchaseService(w.Db, new ExchangeRateService(w.Db), null, w.Resolver),
            Adjustments = new PurchaseCostAdjustmentService(w.Db),
            Sales = new SalesService(w.Db, perms, w.Resolver),
        };
    }

    public async Task<(Product Product, ProductUnit Unit)> ProductAsync(Guid? categoryId = null, Guid? subcategoryId = null)
    {
        var product = await W.AddProductAsync("P" + Guid.NewGuid().ToString("N")[..6], categoryId, subcategoryId, "1006");
        var unit = new ProductUnit { Id = Guid.NewGuid(), ProductId = product.Id, UnitId = W.Piece.Id, Unit = W.Piece, IsBaseUnit = true, ConversionFactorToBase = 1m, IsPurchasable = true, IsSellable = true };
        Db.ProductUnits.Add(unit);
        await Db.SaveChangesAsync();
        return (product, unit);
    }

    public Task<Guid> ChargeTypeAsync(string code = "Freight") => Db.PurchaseChargeTypes.Where(t => t.Code == code).Select(t => t.Id).SingleAsync();

    public static PurchaseLineInput Line((Product Product, ProductUnit Unit) p, decimal qty, decimal rate, decimal? mrp = null) =>
        new(p.Product.Id, p.Unit.Id, qty, rate, 0, 0, Mrp: mrp);

    public Task<PurchaseOrder> BuyAsync(IReadOnlyList<PurchaseLineInput> lines, IReadOnlyList<PurchaseChargeInput>? charges = null, decimal billCharges = 0m, Supplier? supplier = null,
        decimal? billDiscountPercent = null, bool inclusive = false) =>
        Purchases.CreatePurchaseAsync(new CreatePurchaseInput((supplier ?? Supplier).Id, D, null, null, PaymentMethod.Cash, 0, lines,
            RatesIncludeTax: inclusive, BillDiscountPercent: billDiscountPercent, BillCharges: billCharges, Charges: charges), UserId);

    public async Task<SalesInvoice> SellAsync((Product Product, ProductUnit Unit) p, decimal qty, decimal price = 100m)
    {
        foreach (var open in await Db.SellingPrices.Where(x => x.ProductUnitId == p.Unit.Id && x.EffectiveTo == null).ToListAsync()) open.EffectiveTo = DateTimeOffset.UtcNow;
        Db.SellingPrices.Add(new SellingPrice { Id = Guid.NewGuid(), ProductUnitId = p.Unit.Id, Price = price, CreatedByUserId = UserId });
        await Db.SaveChangesAsync();
        return await Sales.CreateSaleAsync(new CreateSaleInput(Walk.Id, D, PaymentMethod.Cash, 0m, [new SaleLineInput(p.Product.Id, p.Unit.Id, qty, price, 0m)], null, null, true), UserId);
    }

    public async Task<CostAdjustmentInput> ChargeAsync(decimal amount, AllocationBasis basis = AllocationBasis.Value, string reason = "Freight bill arrived late", string key = "") =>
        new(D, reason, [new CostAdjustmentChargeInput(await ChargeTypeAsync(), amount, basis)], key.Length == 0 ? null : key);

    public Task<PurchaseBatch> BatchOfAsync(PurchaseOrderLine line) => Db.PurchaseBatches.AsNoTracking().SingleAsync(b => b.PurchaseOrderLineId == line.Id);

    public static async Task<DomainValidationException> RejectedAsync(Func<Task> act) => await Assert.ThrowsAsync<DomainValidationException>(act);
}
