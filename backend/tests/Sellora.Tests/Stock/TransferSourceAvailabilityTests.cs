using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Stock;

/// <summary>
/// FI-D52: POST /stock-transfers/source-availability. available = on hand − reserved at the source; Enough / Partial / None for everyone;
/// the exact quantity only for a member of the source branch (or company-level for a company-level source). Main store holds 100 pens.
/// </summary>
public class TransferSourceAvailabilityTests
{
    private static async Task<TransferWorld> WorldAsync()
    {
        var w = await TransferWorld.CreateAsync();
        await w.StockPenAsync(w.L.MainStore, 100m);
        await using var db = w.Db();
        (await db.StockItems.SingleAsync(i => i.StockLocationId == w.L.MainStore && i.ProductId == w.PenId)).ReservedQuantity = 30m; // 70 available
        await db.SaveChangesAsync();
        return w;
    }

    private static async Task<ActionResult<SourceAvailabilityDto>> AskAsync(TransferWorld w, Guid active, IReadOnlySet<Guid>? allowed, Guid source, params (Guid Product, decimal Qty)[] lines)
    {
        var branch = new BranchContext();
        branch.Set(active, allowed);
        var permissions = TransferWorld.Everything();
        await using var db = new SelloraDbContext(w.W.Options, TestCompany.Context, branch);
        var controller = new StockTransfersController(new StockTransferService(db, permissions), db, branch, permissions);
        return await controller.SourceAvailability(new SourceAvailabilityRequest(source, lines.Select(l => new SourceAvailabilityLineRequest(l.Product, l.Qty)).ToList()), default);
    }

    private static SourceAvailabilityDto Ok(ActionResult<SourceAvailabilityDto> r) => (SourceAvailabilityDto)Assert.IsType<OkObjectResult>(r.Result).Value!;

    [Theory]
    [InlineData(50, "Enough")]
    [InlineData(70, "Enough")]   // exactly the available quantity
    [InlineData(80, "Partial")]
    public async Task SourceBranchMember_SeesTheExactAvailable_OnHandMinusReserved(double requested, string status)
    {
        var w = await WorldAsync();
        var res = Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.MainStore, (w.PenId, (decimal)requested)));

        Assert.True(res.ExactQuantities);
        var line = Assert.Single(res.Lines);
        Assert.Equal(status, line.Status);
        Assert.Equal(70m, line.AvailableBaseQty);
    }

    [Fact]
    public async Task RequestingBranchUser_GetsOnlyTheStatus_NeverTheSourcesNumbers()
    {
        var w = await WorldAsync();
        var res = Ok(await AskAsync(w, w.Blr, new HashSet<Guid> { w.Blr }, w.L.MainStore, (w.PenId, 80m)));

        Assert.False(res.ExactQuantities);
        var line = Assert.Single(res.Lines);
        Assert.Equal("Partial", line.Status);
        Assert.Null(line.AvailableBaseQty);
    }

    [Fact]
    public async Task NoStockRow_IsNone_AndTheSameProductTwiceIsSummed()
    {
        var w = await WorldAsync();
        var none = Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.MainWarehouse, (w.PenId, 1m)));
        Assert.Equal("None", Assert.Single(none.Lines).Status);

        var summed = Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.MainStore, (w.PenId, 40m), (w.PenId, 40m)));
        var line = Assert.Single(summed.Lines);
        Assert.Equal(80m, line.RequestedBaseQty);
        Assert.Equal("Partial", line.Status);
    }

    [Fact]
    public async Task CompanyLevelSource_ExactOnlyForACompanyWideMember()
    {
        var w = await WorldAsync();
        var companyWide = Ok(await AskAsync(w, w.Main, null, w.L.CompanyWarehouse, (w.PenId, 1m)));
        Assert.True(companyWide.ExactQuantities);
        var branchOnly = Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.CompanyWarehouse, (w.PenId, 1m)));
        Assert.False(branchOnly.ExactQuantities);
        Assert.Null(Assert.Single(branchOnly.Lines).AvailableBaseQty);
    }

    [Fact]
    public async Task UnknownOrTransitSource_IsA400OnSourceLocationId()
    {
        var w = await WorldAsync();
        var unknown = await AskAsync(w, w.Main, null, Guid.NewGuid(), (w.PenId, 1m));
        var transit = await AskAsync(w, w.Main, null, w.L.Transit, (w.PenId, 1m));
        foreach (var r in new[] { unknown, transit })
        {
            var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>(r.Result).Value);
            Assert.Contains("sourceLocationId", problem.Errors.Keys);
        }
    }

    [Fact]
    public async Task VehicleSource_FollowsItsAssignedBranch_AndACentralVehicleIsCompanyLevel()
    {
        var w = await WorldAsync();
        // BLR van: exact for BLR members only; central van: exact only for a company-wide member.
        Assert.True(Ok(await AskAsync(w, w.Blr, new HashSet<Guid> { w.Blr }, w.L.BlrVan, (w.PenId, 1m))).ExactQuantities);
        Assert.False(Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.BlrVan, (w.PenId, 1m))).ExactQuantities);
        Assert.False(Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.CentralVan, (w.PenId, 1m))).ExactQuantities);
        Assert.True(Ok(await AskAsync(w, w.Main, null, w.L.CentralVan, (w.PenId, 1m))).ExactQuantities);
    }

    [Fact]
    public async Task AMemberOfBothBranches_SeesTheExactQuantity_WhateverTheActiveBranch()
    {
        var w = await WorldAsync();
        var res = Ok(await AskAsync(w, w.Blr, new HashSet<Guid> { w.Main, w.Blr }, w.L.MainStore, (w.PenId, 1m)));
        Assert.True(res.ExactQuantities);
        Assert.Equal(70m, Assert.Single(res.Lines).AvailableBaseQty);
    }

    [Fact]
    public async Task ReservedAboveOnHand_IsClampedToNone()
    {
        var w = await WorldAsync();
        await using (var db = w.Db())
        {
            (await db.StockItems.SingleAsync(i => i.StockLocationId == w.L.MainStore && i.ProductId == w.PenId)).QuantityOnHand = 20m; // reserved 30
            await db.SaveChangesAsync();
        }
        var line = Assert.Single(Ok(await AskAsync(w, w.Main, new HashSet<Guid> { w.Main }, w.L.MainStore, (w.PenId, 1m))).Lines);
        Assert.Equal("None", line.Status);
        Assert.Equal(0m, line.AvailableBaseQty);
    }
}
