using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Infrastructure;

/// <summary>
/// Phase 1 multi-company filter mechanics (design D3): T1 every model entity type is classified and carries the
/// "Company" filter exactly when it must; T2 fail-closed reads, stamping, cross-company write refusal and the
/// set-once company context.
/// </summary>
public class CompanyQueryFilterTests
{
    private static readonly Type[] Platform =
    [
        typeof(User), typeof(Permission), typeof(RefreshToken),
        typeof(Unit), typeof(Currency), typeof(Company), typeof(UserCompanyMembership),
        // country-state-masters D1: global reference data, like Currency (no CompanyId, no tenant filter).
        typeof(Country), typeof(State),
        // Phase 6: the governance catalogue, platform administrators and the platform audit trail belong to no company.
        typeof(GovernancePermission), typeof(PlatformAdministrator), typeof(PlatformAuditEvent),
        // Notifications N4: operational job state, global.
        typeof(MaintenanceJobRun),
        // AI assist: provider connections are platform-level (D14); the Data Protection key ring belongs to no company (D15).
        typeof(AiProviderConnection), typeof(Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey),
        // Payment gateway: the catalog of offered gateways is platform-level.
        typeof(PaymentGatewayCatalogItem),
    ];

    // Children without their own CompanyId: filtered through their parent navigation.
    private static readonly Type[] Inherited =
    [
        typeof(PurchaseOrderLine), typeof(PurchasePayment), typeof(PurchaseReturnLine), typeof(SalesInvoiceLine),
        typeof(SalesPayment), typeof(SalesReturnLine), typeof(SalesInvoiceLineBatchConsumption), typeof(SellingPrice),
        // Phase 7: role grants are filtered through their (now company-owned) role.
        typeof(RolePermission),
        // Tax profiles (D1): the line tax rows are filtered through their line's header.
        typeof(SalesInvoiceLineTax), typeof(PurchaseOrderLineTax), typeof(SalesReturnLineTax), typeof(PurchaseReturnLineTax),
        // R3c: charge allocations, landed-cost lines and bulk price run lines follow their charge, adjustment or run.
        typeof(PurchaseChargeAllocation), typeof(PurchaseCostAdjustmentLine), typeof(PriceChangeBatchLine),
        // R5a: targets, chosen branches and price levels follow their offer.
        typeof(OfferTarget), typeof(OfferBranch), typeof(OfferPriceLevel),
    ];

    private static SelloraDbContext NewDb(ICompanyContext context, string? name = null) =>
        new(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(name ?? Guid.NewGuid().ToString()).Options, context, TestCompany.Branch);

    private static bool HasCompanyFilter(Microsoft.EntityFrameworkCore.Metadata.IEntityType type) =>
        type.GetDeclaredQueryFilters().Any(f => f.Key == CompanyQueryFilter.Name);

    private static IEnumerable<Microsoft.EntityFrameworkCore.Metadata.IEntityType> ModelTypes(SelloraDbContext db) =>
        db.Model.GetEntityTypes().Where(t => !t.IsOwned());

    [Fact]
    public void Model_EveryEntityType_IsClassifiedExactlyOnce()
    {
        using var db = NewDb(TestCompany.Context);
        foreach (var type in ModelTypes(db))
        {
            var clr = type.ClrType;
            var classes = new[] { Platform.Contains(clr), typeof(ICompanyOwned).IsAssignableFrom(clr), Inherited.Contains(clr) };
            Assert.True(classes.Count(c => c) == 1,
                $"{clr.Name} must be classified exactly once as Platform, CompanyOwned (ICompanyOwned) or Inherited — classify the new entity in CompanyQueryFilterTests.");
        }
    }

    [Fact]
    public void Model_CompanyOwnedAndInheritedTypes_HaveCompanyFilterAndPlatformTypesDoNot()
    {
        using var db = NewDb(TestCompany.Context);
        foreach (var type in ModelTypes(db))
        {
            var clr = type.ClrType;
            var mustFilter = typeof(ICompanyOwned).IsAssignableFrom(clr) || Inherited.Contains(clr);
            Assert.True(mustFilter == HasCompanyFilter(type),
                mustFilter ? $"{clr.Name} is company data but has no \"{CompanyQueryFilter.Name}\" query filter."
                           : $"{clr.Name} is a platform type and must not carry the \"{CompanyQueryFilter.Name}\" filter.");
        }
    }

    [Fact]
    public void Model_CompanyOwnedTypes_AreTheDesignedTypes()
    {
        using var db = NewDb(TestCompany.Context);
        var owned = ModelTypes(db).Select(t => t.ClrType).Where(t => typeof(ICompanyOwned).IsAssignableFrom(t)).Select(t => t.Name).Order().ToArray();
        string[] expected =
        [
            "AiUsageCounter", "Announcement", "AnnouncementTarget", "AuditEvent", "BatchLocationBalance", "Branch", "BusinessSettings", "CompanyAiSettings", "CompanyFeature", "CompanyGovernanceMember", "Consignment", "ConsignmentDisposition", "ConsignmentDispositionLine", "ConsignmentLine", "ConsignmentReceipt", "ConsignmentReceiptLine", "ConsignmentSendBack", "ConsignmentSendBackLine", "CostVariance", "Customer", "DocumentSequence", "ExchangeRate", "Expense", "ExpenseCategory", "FinancialAccount",
            "FinancialTransaction", "GatewayPayment", "GatewayRefund", "GatewayWebhookEvent", "GovernanceMemberPermission", "IdempotencyKey", "MarkupRule", "Notification", "NotificationAudience", "NotificationRead", "NotificationReadState", "Offer", "PaymentGatewayConnection", "PaymentLink", "PaymentReferenceClaim", "PriceChangeBatch", "PriceLevelLabel", "PrintDocumentTypeSettings", "PrintLog", "PrintLogo", "PrintSettings", "Product", "ProductBranchSetting", "ProductCategory", "ProductSubcategory", "ProductUnit", "PurchaseBatch", "PurchaseCharge", "PurchaseChargeType", "PurchaseCostAdjustment", "PurchaseOrder", "PurchaseReturn", "PushSubscription",
            "Role", "SalesInvoice", "SalesReturn", "Shipment", "ShipmentVehicle", "StockAdjustment", "StockItem", "StockLocation", "StockMovement", "StockReservation", "StockTransfer", "StockTransferLine", "StockTransferLineBatch", "StockTransferReceipt", "StockTransferReceiptLine", "Supplier", "Tax", "TaxAssignment", "TaxComponent", "TaxProfile", "TaxProfileVersion", "TaxProfileVersionComponent", "UpiPaymentAttempt", "UserBranchAssignment", "UserDashboardLayout", "UserRoleAssignment", "Vehicle", "Warehouse",
        ];
        Assert.Equal(expected, owned);
    }

    [Fact]
    public void Model_BranchScoping_FiveHeadersRequireABranchTwoMastersAndLocationsAllowNoneAndNothingElseHasOne()
    {
        // Phase 2 T1: BranchScoped(required | optional | none). Branch itself is CompanyOwned (asserted by the classification tests above).
        using var db = NewDb(TestCompany.Context);
        // Phase 9: StockTransfer.BranchId is the creating branch (mandatory); its Source/DestinationBranchId are differently named snapshots.
        string[] required = ["PurchaseOrder", "PurchaseReturn", "SalesInvoice", "SalesReturn", "StockAdjustment", "StockTransfer"];
        // Phase 04: Shipment.BranchId is the owning/source branch, NULL for a company-level source location.
        string[] optional = ["Expense", "FinancialAccount", "Shipment"];
        // DocumentSequence.BranchId is nullable too: NULL = company-level series (EXP); it is a counter scope, not a document tag.
        string[] counterScope = ["DocumentSequence"];
        // Phase 3: StockLocation.BranchId is optional (store/warehouse require it by CHECK; Transit/Vehicle/CompanyWarehouse are company-level).
        string[] locations = ["StockLocation"];
        // Phase 7: Role.BranchId is set only for Branch-scoped roles and UserRoleAssignment.BranchId only for branch-role assignments (CK_Roles_Scope / CK_URA_Scope_Branch); neither is a document tag.
        string[] roleScope = ["Role", "UserRoleAssignment"];
        // Notifications: AnnouncementTarget.BranchId is an audience target (null for role targets, CK_AnnouncementTargets_Kind). Notification.BranchId is a label / deep-link branch, NOT a document tag; visibility uses the audience predicate (no Branch filter).
        string[] notificationLabel = ["Notification", "AnnouncementTarget"];
        // Print documents: PrintSettings.BranchId NULL = the company row; PrintLog.BranchId is a label of where it was printed. Neither is a document tag.
        string[] printScope = ["PrintSettings", "PrintLog"];
        // R3b: SellingPrice.BranchId is the optional branch scope of a price (NULL = company price); the row has no CompanyId (its company filter goes through ProductUnit) and a simple FK (R3b-DQ3), so it is the one BranchId holder that is not company-owned.
        // ProductBranchSetting.BranchId is the mandatory branch of a per-branch product setting, not a document tag; it is NOT branch-filtered (readers pick the branch explicitly).
        string[] priceScope = ["SellingPrice"];
        string[] branchSettings = ["ProductBranchSetting"];
        // R3c: PurchaseCostAdjustment.BranchId (the purchase's branch) and CostVariance.BranchId (where the cost moved) are mandatory document tags; PriceChangeBatch.BranchId is the optional price scope of a bulk run (NULL = company prices).
        // None of the three is branch-filtered yet: the services scope their reads (backend-engineer decides whether to add the "Branch" filter, see the branch-filter test below).
        string[] marginRequired = ["CostVariance", "PurchaseCostAdjustment"];
        string[] marginOptional = ["PriceChangeBatch"];
        // R5a: Offer.BranchId is the owner branch (NULL = company offer, visible to every branch). OfferBranch.BranchId is a branch a company offer was chosen for: a child of the offer without its own CompanyId
        // (its company filter goes through Offer; the service and V__offers-validation.sql O4 check the branch's company).
        string[] offerScope = ["Offer"];
        string[] offerChosenBranch = ["OfferBranch"];

        var required_ = new List<string>();
        var optional_ = new List<string>();
        foreach (var type in ModelTypes(db))
        {
            var property = type.FindProperty("BranchId");
            if (property is null) continue;
            (property.IsNullable ? optional_ : required_).Add(type.ClrType.Name);
            Assert.True(typeof(ICompanyOwned).IsAssignableFrom(type.ClrType) || priceScope.Contains(type.ClrType.Name) || offerChosenBranch.Contains(type.ClrType.Name), $"{type.ClrType.Name} carries a BranchId so it must be company-owned.");
        }
        // Phase 5: UserBranchAssignment.BranchId is mandatory (an allocation, not a document tag); it is NOT branch-filtered (the middleware reads it).
        string[] allocations = ["UserBranchAssignment"];
        Assert.Equal(required.Concat(allocations).Concat(branchSettings).Concat(marginRequired).Concat(offerChosenBranch).Order(), required_.Order());
        Assert.Equal(optional.Concat(counterScope).Concat(locations).Concat(roleScope).Concat(notificationLabel).Concat(printScope).Concat(priceScope).Concat(marginOptional).Concat(offerScope).Order(), optional_.Order());
        Assert.Null(db.Model.FindEntityType(typeof(Branch))!.FindProperty("BranchId"));
    }

    [Fact]
    public void Model_WarehouseAndVehicle_AreCompanyOwned_VehicleCarriesAssignedBranchIdNotBranchId()
    {
        // Phase 4 T1: a vehicle is company-level (its location has no BranchId); the assignment is a separate, optional, composite-FK column.
        using var db = NewDb(TestCompany.Context);
        var vehicle = db.Model.FindEntityType(typeof(Vehicle))!;
        var warehouse = db.Model.FindEntityType(typeof(Warehouse))!;

        Assert.Null(vehicle.FindProperty("BranchId"));
        Assert.Null(warehouse.FindProperty("BranchId"));
        Assert.True(vehicle.FindProperty("AssignedBranchId")!.IsNullable);
        Assert.True(typeof(ICompanyOwned).IsAssignableFrom(typeof(Vehicle)));
        Assert.True(typeof(ICompanyOwned).IsAssignableFrom(typeof(Warehouse)));
        Assert.True(HasCompanyFilter(vehicle));
        Assert.True(HasCompanyFilter(warehouse));
    }

    [Fact]
    public void Model_BranchFilter_IsOnExactlyTheFiveHeadersExpensesAndFinancialAccounts()
    {
        // Phase 5 T2: the named "Branch" filter narrows the five documents (mandatory BranchId) and Expenses/FinancialAccounts (NULL stays visible).
        using var db = NewDb(TestCompany.Context);
        // R5a: a branch offer is hidden from other branches; company offers (NULL) stay visible.
        string[] expected = ["Expense", "FinancialAccount", "Offer", "PurchaseOrder", "PurchaseReturn", "SalesInvoice", "SalesReturn", "Shipment", "StockAdjustment", "StockTransfer"];
        var actual = ModelTypes(db)
            .Where(t => t.GetDeclaredQueryFilters().Any(f => f.Key == BranchQueryFilter.Name))
            .Select(t => t.ClrType.Name).Order().ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Model_UserBranchAssignmentAndAuditEvent_AreCompanyOwnedAndFiltered()
    {
        using var db = NewDb(TestCompany.Context);
        foreach (var clr in new[] { typeof(UserBranchAssignment), typeof(AuditEvent) })
        {
            Assert.True(typeof(ICompanyOwned).IsAssignableFrom(clr));
            Assert.True(HasCompanyFilter(db.Model.FindEntityType(clr)!), clr.Name);
        }
    }

    [Fact]
    public async Task Query_NoCompanyContext_EveryFilteredSetReturnsNoRows()
    {
        var name = Guid.NewGuid().ToString();
        await using (var seed = NewDb(TestCompany.Context, name))
        {
            seed.Taxes.Add(new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 5 });
            await seed.SaveChangesAsync();
        }

        await using var none = NewDb(CompanyContext.None, name);
        Assert.Equal(0, await none.Taxes.CountAsync());
        foreach (var type in ModelTypes(none).Where(HasCompanyFilter))
        {
            var count = await (Task<int>)typeof(CompanyQueryFilterTests).GetMethod(nameof(CountOf), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .MakeGenericMethod(type.ClrType).Invoke(null, [none])!;
            Assert.True(count == 0, $"{type.ClrType.Name} returned {count} rows without a company context.");
        }
    }

    private static Task<int> CountOf<T>(SelloraDbContext db) where T : class => db.Set<T>().CountAsync();

    [Fact]
    public async Task Query_OtherCompanyContext_SeesOnlyItsOwnRows()
    {
        var name = Guid.NewGuid().ToString();
        await using (var a = NewDb(TestCompany.Context, name))
        {
            a.Taxes.Add(new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 5 });
            await a.SaveChangesAsync();
        }
        await using (var b = NewDb(TestCompany.For(TestCompany.OtherId), name))
        {
            b.Taxes.Add(new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 12 });
            await b.SaveChangesAsync();
        }

        await using var readA = NewDb(TestCompany.Context, name);
        await using var readB = NewDb(TestCompany.For(TestCompany.OtherId), name);
        Assert.Equal(5m, (await readA.Taxes.SingleAsync()).RatePercent);
        Assert.Equal(12m, (await readB.Taxes.SingleAsync()).RatePercent);
        Assert.Equal(2, await readA.Taxes.IgnoreQueryFilters([CompanyQueryFilter.Name]).CountAsync());
    }

    [Fact]
    public async Task SaveChanges_AddedCompanyOwnedWithEmptyCompanyId_IsStampedWithCurrentCompany()
    {
        await using var db = NewDb(TestCompany.Context);
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 5 };
        db.Taxes.Add(tax);

        await db.SaveChangesAsync();

        Assert.Equal(TestCompany.DefaultId, tax.CompanyId);
    }

    [Fact]
    public async Task SaveChanges_NoCompanyContext_ThrowsForAddedCompanyOwned()
    {
        await using var db = NewDb(CompanyContext.None);
        db.Taxes.Add(new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 5 });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task SaveChanges_AddedWithAnotherCompanyId_Throws()
    {
        await using var db = NewDb(TestCompany.Context);
        db.Taxes.Add(new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 5, CompanyId = TestCompany.OtherId });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task SaveChanges_ChangingCompanyIdOfExistingRow_Throws()
    {
        await using var db = NewDb(TestCompany.Context);
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST", RatePercent = 5 };
        db.Taxes.Add(tax);
        await db.SaveChangesAsync();

        tax.CompanyId = TestCompany.OtherId;

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void Set_SecondDifferentCompany_Throws()
    {
        var context = new CompanyContext();
        context.Set(TestCompany.DefaultId);

        Assert.Throws<InvalidOperationException>(() => context.Set(TestCompany.OtherId));
        Assert.Equal(TestCompany.DefaultId, context.CompanyId);
    }

    [Fact]
    public void Set_SameCompanyTwice_IsAllowed()
    {
        var context = new CompanyContext();
        context.Set(TestCompany.DefaultId);

        context.Set(TestCompany.DefaultId);

        Assert.Equal(TestCompany.DefaultId, context.RequireCompanyId());
    }

    [Fact]
    public void Set_EmptyId_Throws()
    {
        Assert.Throws<ArgumentException>(() => new CompanyContext().Set(Guid.Empty));
    }

    [Fact]
    public void RequireCompanyId_NoCompany_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new CompanyContext().RequireCompanyId());
        Assert.Throws<InvalidOperationException>(() => CompanyContext.None.RequireCompanyId());
        Assert.Null(CompanyContext.None.CompanyId);
    }
}
