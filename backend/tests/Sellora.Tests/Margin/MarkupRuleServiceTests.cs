using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Pricing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>R3c markup rules: validation (AC-3), one active rule per key (AC-4), audit (AC-1), the fixed key, deactivation and the DQ1 permission rule.</summary>
public class MarkupRuleServiceTests
{
    private sealed record Rules(MarginFixture F, MarkupRuleService Service, ProductCategory Grocery, ProductSubcategory Rice, ProductSubcategory Pulses, ProductCategory Dairy);

    private static async Task<Rules> SetupAsync(params string[] permissions)
    {
        var f = await MarginFixture.CreateAsync();
        var grocery = await f.W.AddCategoryAsync("GRO", "Grocery");
        var dairy = await f.W.AddCategoryAsync("DAI", "Dairy");
        var rice = await f.W.AddSubcategoryAsync(grocery, "RICE", "Rice");
        var pulses = await f.W.AddSubcategoryAsync(dairy, "MILK", "Milk");
        return new Rules(f, new MarkupRuleService(f.Db, new FakeEffectivePermissions(permissions.Length == 0 ? ["Inventory.Price"] : permissions)), grocery, rice, pulses, dairy);
    }

    private static MarkupRuleInput Input(Guid category, Guid? sub = null, PriceLevel? level = null, decimal percent = 12m,
        MarkupRoundingMode rounding = MarkupRoundingMode.Nearest1, RoundingDirection direction = RoundingDirection.Nearest) => new(category, sub, level, percent, rounding, direction);

    [Fact]
    public async Task Create_StoresTheRule_AndAuditsWhoCreatedIt_AC1()
    {
        var s = await SetupAsync();

        var rule = await s.Service.CreateAsync(Input(s.Grocery.Id), s.F.UserId);

        var stored = await s.F.Db.MarkupRules.AsNoTracking().SingleAsync();
        Assert.Equal((s.Grocery.Id, null, null, 12m, MarkupRoundingMode.Nearest1, true, s.F.UserId), (stored.CategoryId, stored.SubcategoryId, stored.PriceLevel, stored.MarkupPercent, stored.RoundingMode, stored.IsActive, stored.CreatedByUserId));
        var audit = Assert.Single(s.F.Db.AuditEvents, e => e.Action == MarginAuditActions.MarkupRuleCreated);
        Assert.Equal((rule.Id, s.F.UserId), (audit.TargetId, audit.ActorUserId));
    }

    [Theory]
    [InlineData(-5, "markupPercent")]
    [InlineData(1000.01, "markupPercent")]
    [InlineData(12.00001, "markupPercent")]
    public async Task Create_InvalidMarkup_IsRejectedOnMarkupPercent_AndNothingIsStored_AC3(double percent, string field)
    {
        var s = await SetupAsync();

        var ex = await RejectedAsync(() => s.Service.CreateAsync(Input(s.Grocery.Id, percent: (decimal)percent), s.F.UserId));

        Assert.Equal(field, ex.Field);
        Assert.Empty(s.F.Db.MarkupRules);
    }

    [Fact]
    public async Task Create_ZeroAndThousandPercent_AreValid_E15()
    {
        var s = await SetupAsync();

        await s.Service.CreateAsync(Input(s.Grocery.Id, percent: 0m), s.F.UserId);
        await s.Service.CreateAsync(Input(s.Dairy.Id, percent: 1000m), s.F.UserId);

        Assert.Equal(2, await s.F.Db.MarkupRules.CountAsync());
    }

    [Fact]
    public async Task Create_SubcategoryOfAnotherCategory_IsRejectedOnSubcategoryId()
    {
        var s = await SetupAsync();

        var ex = await RejectedAsync(() => s.Service.CreateAsync(Input(s.Grocery.Id, s.Pulses.Id), s.F.UserId));

        Assert.Equal("subcategoryId", ex.Field);
    }

    [Fact]
    public async Task Create_UnknownCategory_IsRejectedOnCategoryId()
    {
        var s = await SetupAsync();

        Assert.Equal("categoryId", (await RejectedAsync(() => s.Service.CreateAsync(Input(Guid.NewGuid()), s.F.UserId))).Field);
    }

    [Fact]
    public async Task Create_SecondActiveRuleForTheSameKey_IsRejectedOnTheKey_AndTheFirstStays_AC4()
    {
        var s = await SetupAsync();
        await s.Service.CreateAsync(Input(s.Grocery.Id, percent: 10m), s.F.UserId);

        var ex = await RejectedAsync(() => s.Service.CreateAsync(Input(s.Grocery.Id, percent: 20m), s.F.UserId));

        Assert.Equal("categoryId", ex.Field);
        Assert.Equal(10m, (await s.F.Db.MarkupRules.AsNoTracking().SingleAsync()).MarkupPercent);
    }

    [Fact]
    public async Task Create_DifferentSubcategoryOrLevel_IsADifferentKey_AndADeactivatedRuleFreesItsKey()
    {
        var s = await SetupAsync();
        var first = await s.Service.CreateAsync(Input(s.Grocery.Id), s.F.UserId);

        await s.Service.CreateAsync(Input(s.Grocery.Id, s.Rice.Id), s.F.UserId);
        await s.Service.CreateAsync(Input(s.Grocery.Id, level: PriceLevel.Wholesale), s.F.UserId);
        await s.Service.DeactivateAsync(first.Id, s.F.UserId);
        await s.Service.CreateAsync(Input(s.Grocery.Id, percent: 15m), s.F.UserId);

        Assert.Equal(3, await s.F.Db.MarkupRules.CountAsync(r => r.IsActive));
    }

    [Fact]
    public async Task Update_ChangesMarkupAndRounding_ButNotTheKey_AndAudits()
    {
        var s = await SetupAsync();
        var rule = await s.Service.CreateAsync(Input(s.Grocery.Id), s.F.UserId);

        var updated = await s.Service.UpdateAsync(rule.Id, Input(s.Grocery.Id, percent: 20m, rounding: MarkupRoundingMode.EndIn9, direction: RoundingDirection.Up), s.F.UserId);
        var key = await RejectedAsync(() => s.Service.UpdateAsync(rule.Id, Input(s.Grocery.Id, s.Rice.Id), s.F.UserId));

        Assert.Equal((20m, MarkupRoundingMode.EndIn9, RoundingDirection.Up), (updated!.MarkupPercent, updated.RoundingMode, updated.RoundingDirection));
        Assert.Equal("categoryId", key.Field);
        Assert.Contains(s.F.Db.AuditEvents, e => e.Action == MarginAuditActions.MarkupRuleUpdated && e.TargetId == rule.Id);
        Assert.Null(await s.Service.UpdateAsync(Guid.NewGuid(), Input(s.Grocery.Id), s.F.UserId));
    }

    [Fact]
    public async Task Deactivate_KeepsTheRowAndAudits_AndIsIdempotent()
    {
        var s = await SetupAsync();
        var rule = await s.Service.CreateAsync(Input(s.Grocery.Id), s.F.UserId);

        Assert.True(await s.Service.DeactivateAsync(rule.Id, s.F.UserId));
        Assert.True(await s.Service.DeactivateAsync(rule.Id, s.F.UserId));
        Assert.False(await s.Service.DeactivateAsync(Guid.NewGuid(), s.F.UserId));

        Assert.False((await s.F.Db.MarkupRules.AsNoTracking().SingleAsync()).IsActive);
        Assert.Single(s.F.Db.AuditEvents, e => e.Action == MarginAuditActions.MarkupRuleDeactivated);
    }

    [Fact]
    public async Task Write_WithoutCompanyLevelInventoryPrice_IsForbidden_DQ1()
    {
        var s = await SetupAsync("Purchase.View");

        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => s.Service.CreateAsync(Input(s.Grocery.Id), s.F.UserId));
        Assert.Empty(s.F.Db.MarkupRules);
    }

    [Fact]
    public async Task Write_ByAMemberLimitedToSomeBranches_IsForbidden_EvenWithTheCode_DQ1()
    {
        var s = await SetupAsync();
        var limited = new BranchContext();
        limited.Set(TestCompany.MainBranchId, new HashSet<Guid> { TestCompany.MainBranchId });
        await using var db = new SelloraDbContext(s.F.W.Options, TestCompany.Context, limited);
        var service = new MarkupRuleService(db, new FakeEffectivePermissions("Inventory.Price"));

        await Assert.ThrowsAsync<PriceAccessForbiddenException>(() => service.CreateAsync(Input(s.Grocery.Id), s.F.UserId));
    }
}
