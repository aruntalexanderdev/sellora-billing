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
public class SalesPreviewApiTests(PostgresFixture postgres)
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
