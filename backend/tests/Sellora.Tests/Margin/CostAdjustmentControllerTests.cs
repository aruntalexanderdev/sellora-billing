using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Margin;

/// <summary>R3c-DQ1: posting a late charge needs Purchase.Edit and reversing it Purchase.Cancel AT THE PURCHASE'S BRANCH (a code held at another branch is not enough); the contract's 201 / 400 / 404.</summary>
public class CostAdjustmentControllerTests
{
    private sealed class FixedPermissions(EffectivePermissionSet set) : IEffectivePermissionService
    {
        public Task<EffectivePermissionSet> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default) => Task.FromResult(set);
        public Task<EffectivePermissionSet> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(set);
    }

    private static EffectivePermissionSet AtBranch(Guid branchId, params string[] codes) =>
        new(false, new HashSet<string>(), new Dictionary<Guid, IReadOnlySet<string>> { [branchId] = codes.ToHashSet() });

    private static PurchaseCostAdjustmentsController Controller(MarginFixture f, IEffectivePermissionService permissions)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, f.UserId.ToString())], "test"));
        return new PurchaseCostAdjustmentsController(f.Db, f.Adjustments, permissions) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } } };
    }

    private static async Task<CostAdjustmentRequest> RequestAsync(MarginFixture f) =>
        new(MarginFixture.D, "Late freight", [new PurchaseChargeRequest(await f.ChargeTypeAsync(), 50m)]);

    [Fact]
    public async Task Create_WithPurchaseEditAtAnotherBranchOnly_IsForbidden_AndWritesNothing()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([MarginFixture.Line(p, 10, 10m)]);
        var elsewhere = AtBranch(Guid.NewGuid(), "Purchase.Edit");

        var result = await Controller(f, new FixedPermissions(elsewhere)).Create(purchase.Id, await RequestAsync(f), default);

        Assert.Equal(403, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.Empty(f.Db.PurchaseCostAdjustments);
    }

    [Fact]
    public async Task Create_WithPurchaseEditAtThePurchasesBranch_Succeeds_With201AndTheDocument()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([MarginFixture.Line(p, 10, 10m)]);

        var result = await Controller(f, new FixedPermissions(AtBranch(purchase.BranchId, "Purchase.Edit"))).Create(purchase.Id, await RequestAsync(f), default);

        var created = Assert.IsType<CreatedResult>(result.Result);
        var detail = Assert.IsType<CostAdjustmentDetailDto>(created.Value);
        Assert.Equal((PurchaseCostAdjustmentKind.Charge, 50m, 1, 2), (detail.Kind, detail.TotalAmount, detail.Charges.Count, detail.Lines.Count)); // one location row and the remainder row
        Assert.Equal(purchase.PurchaseNo, detail.PurchaseNo);
    }

    [Fact]
    public async Task Create_ValidationErrors_Are400OnTheField_AndAnUnknownPurchaseIs404()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([MarginFixture.Line(p, 10, 10m)]);
        var controller = Controller(f, new FakeEffectivePermissions("Purchase.Edit"));

        var bad = await controller.Create(purchase.Id, (await RequestAsync(f)) with { Reason = null }, default);
        var missing = await Controller(f, new FakeEffectivePermissions("Purchase.Edit")).Create(Guid.NewGuid(), await RequestAsync(f), default); // a controller keeps its ModelState

        var problem = Assert.IsType<ObjectResult>(bad.Result);
        Assert.Contains("reason", Assert.IsType<ValidationProblemDetails>(problem.Value).Errors.Keys);
        Assert.IsType<NotFoundResult>(missing.Result);
    }

    [Fact]
    public async Task Reverse_NeedsPurchaseCancelAtTheBranch_AndAnUnknownDocumentIs404()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([MarginFixture.Line(p, 10, 10m)]);
        var adjustment = (await f.Adjustments.CreateAsync(purchase.Id, new(MarginFixture.D, "x", [new(await f.ChargeTypeAsync(), 50m)]), f.UserId))!;

        var denied = await Controller(f, new FixedPermissions(AtBranch(purchase.BranchId, "Purchase.Edit"))).Reverse(adjustment.Id, new ReverseCostAdjustmentRequest("wrong"), default);
        var allowed = await Controller(f, new FixedPermissions(AtBranch(purchase.BranchId, "Purchase.Cancel"))).Reverse(adjustment.Id, new ReverseCostAdjustmentRequest("wrong"), default);
        var unknown = await Controller(f, new FakeEffectivePermissions("Purchase.Cancel")).Reverse(Guid.NewGuid(), new ReverseCostAdjustmentRequest("wrong"), default);

        Assert.Equal(403, Assert.IsType<ObjectResult>(denied.Result).StatusCode);
        Assert.Equal(PurchaseCostAdjustmentKind.Reversal, Assert.IsType<CostAdjustmentDetailDto>(Assert.IsType<CreatedResult>(allowed.Result).Value).Kind);
        Assert.IsType<NotFoundResult>(unknown.Result);
    }

    [Fact]
    public async Task ListForPurchase_UnknownPurchaseIs404_AndTheListShowsTheDocuments()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([MarginFixture.Line(p, 10, 10m)]);
        await f.Adjustments.CreateAsync(purchase.Id, new(MarginFixture.D, "x", [new(await f.ChargeTypeAsync(), 50m)]), f.UserId);
        var controller = Controller(f, new FakeEffectivePermissions("Purchase.View"));

        var list = Assert.IsType<OkObjectResult>((await controller.ListForPurchase(purchase.Id, default)).Result);
        var missing = await controller.ListForPurchase(Guid.NewGuid(), default);

        Assert.Equal("LCA-0001", Assert.Single((IReadOnlyList<CostAdjustmentListItemDto>)list.Value!).AdjustmentNo);
        Assert.IsType<NotFoundResult>(missing.Result);
    }

    [Fact]
    public async Task PurchaseDetail_ShowsTheTypedChargesAllocationsAndTheBatchCostNow()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var purchase = await f.BuyAsync([MarginFixture.Line(p, 10, 10m)], [new Sellora.Domain.Purchasing.PurchaseChargeInput(await f.ChargeTypeAsync(), 20m)]);
        await f.Adjustments.CreateAsync(purchase.Id, new(MarginFixture.D, "late", [new(await f.ChargeTypeAsync("Packing"), 30m)]), f.UserId);
        var controller = new PurchasesController(f.Db, f.Purchases, new FakeEffectivePermissions("Purchase.View", "Inventory.View"));

        var dto = Assert.IsType<PurchaseDetailDto>(Assert.IsType<OkObjectResult>((await controller.Get(purchase.Id, null, default)).Result).Value);

        Assert.Equal(["Freight", "Packing"], dto.Charges!.Select(c => c.ChargeTypeName));
        Assert.Equal((null, "LCA-0001"), (dto.Charges![0].CostAdjustmentNo, dto.Charges[1].CostAdjustmentNo));
        Assert.Equal(20m, dto.Charges[0].Allocations.Sum(a => a.Amount));
        var line = dto.Lines.Single();
        Assert.Equal((12m, 15m), (line.UnitCost, line.BatchUnitCostNow)); // receipt cost 10 + 20/10 freight; the late 30 adds 3.00 per unit
    }
}
