using System.Net;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Entities;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>R5a step 1, POST /api/v1/sales/preview on Npgsql: its queries translate, it gives the total POST /sales then accepts, and it leaves the stock alone.</summary>
[Collection(PostgresCollection.Name)]
public class SalesPreviewApiTests(PostgresFixture postgres, Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Route = "/api/v1/sales/preview";

    [Fact]
    public async Task Preview_ThenSaveWithItsTotal_Succeeds_AndThePreviewIssuedNoStock()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        await w.EnsureBranchStockAsync(branch, 5m);
        async Task<decimal> OnHandAsync()
        {
            await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
            var store = await StockSeed.StoreOfAsync(db, branch);
            return await db.StockItems.Where(s => s.StockLocationId == store && s.ProductId == w.ProductId).SumAsync(s => s.QuantityOnHand);
        }
        var before = await OnHandAsync();

        var previewed = await w.SendAsync(HttpMethod.Post, Route,
            new SalePreviewRequest(w.CustomerId, Today, [new SalePreviewLineRequest(w.ProductId, w.ProductUnitId, 3m, 33.33m, 1.11m)], BillDiscountPercent: 2.5m, BillCharges: 4m), branch);

        Assert.True(previewed.StatusCode == HttpStatusCode.OK, await previewed.Content.ReadAsStringAsync());
        var preview = await JsonAsync(previewed);
        var total = preview.GetProperty("tax").GetProperty("grandTotal").GetDecimal();
        Assert.True(total > 0m);
        Assert.False(preview.GetProperty("lines")[0].GetProperty("stockShort").GetBoolean());
        Assert.Equal(before, await OnHandAsync());

        var saved = await w.SendAsync(HttpMethod.Post, "/api/v1/sales",
            new CreateSaleRequest(w.CustomerId, Today, PaymentMethod.Cash, 0m, [new CreateSaleLineRequest(w.ProductId, w.ProductUnitId, 3m, 33.33m, 1.11m, true)],
                BillDiscountPercent: 2.5m, BillCharges: 4m, ExpectedGrandTotal: total), branch);

        Assert.True(saved.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
        Assert.Equal(total, (await JsonAsync(saved)).GetProperty("grandTotal").GetDecimal());
        Assert.Equal(before - 3m, await OnHandAsync());
    }

    // ---- offers (step 4) ----

    /// <summary>The company is Indian: "today" at the till, which is not always the UTC date.</summary>
    private static DateOnly ShopToday => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")).DateTime);

    private static Offer OfferFor(BranchApiWorld w, Guid branch, OfferKind kind, decimal value, decimal? min = null)
    {
        var offer = new Offer
        {
            Id = Guid.NewGuid(), BranchId = branch, Name = "Till offer", Kind = kind, Value = value, MinBillAmount = min, Status = OfferStatus.Approved, StartsAt = new(2020, 1, 1), EndsAt = new(2099, 1, 1),
            CreatedByUserId = w.AdminId, UpdatedByUserId = w.AdminId, PriceLevels = { new OfferPriceLevel { PriceLevel = PriceLevel.Retail } },
        };
        if (min is null) offer.Targets.Add(new OfferTarget { Id = Guid.NewGuid(), TargetType = OfferTargetType.Product, ProductId = w.ProductId });
        return offer;
    }

    [Fact]
    public async Task BranchOffers_ApplyAtTheirBranchOnly_AreSavedOnTheInvoice_AndPassTheValidationSql()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        var (other, _) = await w.NewBranchAsync();
        await w.EnsureBranchStockAsync(branch, 20m);
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            db.Offers.AddRange(OfferFor(w, branch, OfferKind.LinePercent, 10m), OfferFor(w, branch, OfferKind.BillAmount, 5m, 50m), OfferFor(w, other, OfferKind.LinePercent, 60m));
            await db.SaveChangesAsync();
        }

        // 10 x 20.00 (the list price, no override): 10% off the line, then 5.00 off the bill. The administrator may work in both branches; only this branch's offers count.
        var previewed = await w.SendAsync(HttpMethod.Post, Route, new SalePreviewRequest(w.CustomerId, ShopToday, [new SalePreviewLineRequest(w.ProductId, w.ProductUnitId, 10m, 20m, 0m)]), branch);
        Assert.True(previewed.StatusCode == HttpStatusCode.OK, await previewed.Content.ReadAsStringAsync());
        var preview = await JsonAsync(previewed);
        Assert.Equal((20m, 5m), (preview.GetProperty("lines")[0].GetProperty("offer").GetProperty("amount").GetDecimal(), preview.GetProperty("billOffer").GetProperty("amount").GetDecimal()));

        CreateSaleRequest Sale(decimal? expected) => new(w.CustomerId, ShopToday, PaymentMethod.Cash, 0m, [new CreateSaleLineRequest(w.ProductId, w.ProductUnitId, 10m, 20m, 0m)], ExpectedGrandTotal: expected);
        Assert.Equal(["expectedgrandtotal"], await ErrorFieldsAsync(await w.SendAsync(HttpMethod.Post, "/api/v1/sales", Sale(null), branch)));
        var saved = await w.SendAsync(HttpMethod.Post, "/api/v1/sales", Sale(preview.GetProperty("tax").GetProperty("grandTotal").GetDecimal()), branch);

        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var sale = await JsonAsync(saved);
        var line = sale.GetProperty("lines")[0];
        Assert.Equal((0m, 20m, 5m, 25m), (line.GetProperty("discount").GetDecimal(), line.GetProperty("offer").GetProperty("amount").GetDecimal(), line.GetProperty("billOfferShare").GetDecimal(), sale.GetProperty("discountTotal").GetDecimal()));
        Assert.Equal(("Till offer", 5m, 50m), (sale.GetProperty("billOffer").GetProperty("name").GetString(), sale.GetProperty("billOffer").GetProperty("amount").GetDecimal(), sale.GetProperty("billOfferMinAmount").GetDecimal()));
        // The tax snapshot check blocks a deploy, so it must know that offers are part of the discount.
        foreach (var (id, sql) in ValidationScripts.Statements("offers-validation.sql").Concat(ValidationScripts.Statements("tax-sales-snapshot.sql")))
        {
            Assert.True((await CompanyMigrations.QueryAsync(w.Host.Database, sql, r => r.GetString(0))).Count == 0, id);
        }
    }

    [Fact] // AC25. The limit here is loose so a busy CI machine does not fail it; the measured figure is in the feature spec.
    public async Task TwoHundredOffers_OnAFiftyLineBill_AddLittleTime()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();
        await w.EnsureBranchStockAsync(branch, 200m);
        var cart = new SalePreviewRequest(w.CustomerId, ShopToday, Enumerable.Range(0, 50).Select(_ => new SalePreviewLineRequest(w.ProductId, w.ProductUnitId, 2m, 20m, 0m)).ToArray());
        async Task<double> MedianAsync()
        {
            var times = new List<double>();
            for (var i = 0; i < 15; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var response = await w.SendAsync(HttpMethod.Post, Route, cart, branch);
                times.Add(watch.Elapsed.TotalMilliseconds);
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            }
            return times.Order().ElementAt(times.Count / 2);
        }

        await MedianAsync(); // warm-up
        var without = await MedianAsync();
        await using (var db = w.Host.Database.CreateDbContext(w.CompanyId))
        {
            for (var i = 0; i < 100; i++) db.Offers.AddRange(OfferFor(w, branch, OfferKind.LinePercent, 1m + i / 10m), OfferFor(w, branch, OfferKind.BillPercent, 1m + i / 20m, 10m + i));
            await db.SaveChangesAsync();
        }
        await MedianAsync();
        var with = await MedianAsync();

        output.WriteLine($"AC25 without offers {without:0.0} ms, with 200 offers {with:0.0} ms");
        Assert.True(with - without < 500, $"200 offers added {with - without:0} ms");
    }

    [Fact]
    public async Task Preview_MoreThanTheStock_StillAnswers_WithTheLineMarkedShort()
    {
        var w = await GetAsync(postgres);
        var (branch, _) = await w.NewBranchAsync();

        var response = await w.SendAsync(HttpMethod.Post, Route,
            new SalePreviewRequest(w.CustomerId, Today, [new SalePreviewLineRequest(w.ProductId, w.ProductUnitId, 2m, 10m, 0m)]), branch);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.True((await JsonAsync(response)).GetProperty("lines")[0].GetProperty("stockShort").GetBoolean());
    }
}
