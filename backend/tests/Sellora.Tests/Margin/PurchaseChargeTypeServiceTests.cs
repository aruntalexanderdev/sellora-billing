using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Purchasing;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using static Sellora.Tests.Margin.MarginFixture;

namespace Sellora.Tests.Margin;

/// <summary>R3c-DQ10: the charge type master (code/name rules, the fixed system type "Other", the name snapshot on charges) and its per-company seed.</summary>
public class PurchaseChargeTypeServiceTests
{
    [Fact]
    public async Task Seed_EnsureAsync_IsIdempotent_AndAddsOnlyTheMissingTypes()
    {
        var f = await MarginFixture.CreateAsync();
        var types = await f.Db.PurchaseChargeTypes.AsNoTracking().OrderBy(t => t.SortOrder).ToListAsync();
        Assert.Equal(["Freight", "LoadingUnloading", "Packing", "Other"], types.Select(t => t.Code));
        Assert.Equal(["Other"], types.Where(t => t.IsSystem).Select(t => t.Code));

        await PurchaseChargeTypeSeeder.EnsureAsync(f.Db, f.W.CompanyId, default);
        Assert.Equal(4, await f.Db.PurchaseChargeTypes.CountAsync());

        f.Db.PurchaseChargeTypes.Remove(await f.Db.PurchaseChargeTypes.SingleAsync(t => t.Code == "Packing"));
        await f.Db.SaveChangesAsync();
        await PurchaseChargeTypeSeeder.EnsureAsync(f.Db, f.W.CompanyId, default);

        Assert.Equal(4, await f.Db.PurchaseChargeTypes.CountAsync());
    }

    [Fact]
    public async Task Create_StoresATrimmedActiveNonSystemType()
    {
        var f = await MarginFixture.CreateAsync();

        var type = await new PurchaseChargeTypeService(f.Db).CreateAsync("  Insurance ", " Transit insurance ", 9);

        Assert.Equal(("Insurance", "Transit insurance", true, false, (short)9), (type.Code, type.Name, type.IsActive, type.IsSystem, type.SortOrder));
    }

    [Theory]
    [InlineData("", "Name", "code")]
    [InlineData("1Bad", "Name", "code")]
    [InlineData("has space", "Name", "code")]
    [InlineData("Code", "", "name")]
    public async Task Create_InvalidCodeOrName_IsRejectedOnTheField_AndNothingIsStored(string code, string name, string field)
    {
        var f = await MarginFixture.CreateAsync();

        var ex = await RejectedAsync(() => new PurchaseChargeTypeService(f.Db).CreateAsync(code, name, 0));

        Assert.Equal(field, ex.Field);
        Assert.Equal(4, await f.Db.PurchaseChargeTypes.CountAsync());
    }

    [Fact]
    public async Task Create_TooLongCodeOrName_IsRejected()
    {
        var f = await MarginFixture.CreateAsync();
        var service = new PurchaseChargeTypeService(f.Db);

        Assert.Equal("code", (await RejectedAsync(() => service.CreateAsync(new string('A', 33), "Name", 0))).Field);
        Assert.Equal("name", (await RejectedAsync(() => service.CreateAsync("Okay", new string('n', 61), 0))).Field);
    }

    [Fact]
    public async Task Create_DuplicateCodeOrName_IgnoringCase_IsRejected()
    {
        var f = await MarginFixture.CreateAsync();
        var service = new PurchaseChargeTypeService(f.Db);

        Assert.Equal("code", (await RejectedAsync(() => service.CreateAsync("freight", "Something else", 0))).Field);
        Assert.Equal("name", (await RejectedAsync(() => service.CreateAsync("Fresh", "PACKING", 0))).Field);
    }

    [Fact]
    public async Task Update_RenamesDeactivatesAndReorders_ButTheCodeCannotChange()
    {
        var f = await MarginFixture.CreateAsync();
        var service = new PurchaseChargeTypeService(f.Db);
        var packing = await f.Db.PurchaseChargeTypes.SingleAsync(t => t.Code == "Packing");

        var updated = (await service.UpdateAsync(packing.Id, "Packing", "Packing material", false, 7))!;

        Assert.Equal(("Packing material", false, (short)7), (updated.Name, updated.IsActive, updated.SortOrder));
        Assert.Equal("code", (await RejectedAsync(() => service.UpdateAsync(packing.Id, "Wrapping", "Packing material", true, 7))).Field);
        Assert.Null(await service.UpdateAsync(Guid.NewGuid(), "Nope", "Nope", true, 0));
    }

    [Fact]
    public async Task Update_TheSystemTypeOther_IsFixed_ExceptForARepeatOfItsOwnValues()
    {
        var f = await MarginFixture.CreateAsync();
        var service = new PurchaseChargeTypeService(f.Db);
        var other = await f.Db.PurchaseChargeTypes.AsNoTracking().SingleAsync(t => t.Code == "Other");

        Assert.Equal("name", (await RejectedAsync(() => service.UpdateAsync(other.Id, "Other", "Misc", true, other.SortOrder))).Field);
        Assert.Equal("name", (await RejectedAsync(() => service.UpdateAsync(other.Id, "Other", "Other", false, other.SortOrder))).Field); // can't be deactivated
        Assert.Equal("name", (await RejectedAsync(() => service.UpdateAsync(other.Id, "Other", "Other", true, 99))).Field);

        var same = await service.UpdateAsync(other.Id, "Other", "Other", true, other.SortOrder);
        Assert.True(same!.IsActive);
    }

    [Fact]
    public async Task Rename_KeepsTheNameSnapshottedOnExistingCharges()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var freight = await f.ChargeTypeAsync();
        var purchase = await f.BuyAsync([Line(p, 10, 10m)], [new PurchaseChargeInput(freight, 20m)]);

        await new PurchaseChargeTypeService(f.Db).UpdateAsync(freight, "Freight", "Inbound freight", true, 1);

        var charge = await f.Db.PurchaseCharges.AsNoTracking().SingleAsync(c => c.PurchaseOrderId == purchase.Id);
        Assert.Equal("Freight", charge.ChargeTypeName);
    }

    [Fact]
    public async Task DeactivatedType_CannotBeUsedOnANewPurchase_ButTheOldChargeStays()
    {
        var f = await MarginFixture.CreateAsync();
        var p = await f.ProductAsync();
        var packing = await f.ChargeTypeAsync("Packing");
        var first = await f.BuyAsync([Line(p, 10, 10m)], [new PurchaseChargeInput(packing, 5m)]);
        await new PurchaseChargeTypeService(f.Db).UpdateAsync(packing, "Packing", "Packing", false, 3);

        var ex = await RejectedAsync(() => f.BuyAsync([Line(p, 10, 10m)], [new PurchaseChargeInput(packing, 5m)]));

        Assert.Contains("chargeTypeId", ex.Field, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await f.Db.PurchaseCharges.CountAsync(c => c.PurchaseOrderId == first.Id));
    }
}
