namespace Sellora.Tests.Infrastructure;

/// <summary>
/// T4 skeleton (design D3/§4): source scan guarding the multi-company query filter. <c>IgnoreQueryFilters</c> is a tenant
/// bypass and may appear only at the approved platform sites. Raw-SQL predicate scanning is added in WP4 once WP3 lands.
/// </summary>
public class IgnoreQueryFiltersBypassTests
{
    private static readonly string[] Approved = ["UnitService.cs", "UnitsController.cs", "CurrenciesController.cs"];

    // Phase 5 (D7): company-integrity reads that must see every branch. They bypass ONLY the "Branch" filter (Company stays on).
    private static readonly string[] BranchBypass =
    [
        "DocumentNumbers.cs", "ProductUnitUsage.cs", "FinancialAccountService.cs", "BranchService.cs", "StockLocationUsageService.cs", "StockController.cs", "SalesController.cs", "ExpenseService.cs",
        // Phase 04 (FI-D32): shipment allocation reads requests of other creating branches under the source-location fit; the destination's consignment view reads the shipment header outside its source-branch filter.
        // Tax profiles (TP-1): "is a version used" reads document lines of every branch (TaxVersionUsage; Company stays on).
        "TaxSupport.cs",
        "ShipmentService.cs", "ConsignmentReceivingService.cs", "TransitController.cs", "ShipmentReads.cs", "ConsignmentsController.cs", "StockReservationsController.cs",
        // FI-D57: the trip board shows a return leg (leaving from another branch) under the van of an outbound leg the caller already reads.
        "VehicleTripsController.cs",
        // FI-D58: a send-back joins the outbound and return shipments of two branches; the warehouse / branch location visibility is the scope.
        "SendBacksController.cs",
        // Print P3 (PD-D43): a consignment / send-back challan reads the shipment header(s) outside the Branch filter like the consignment and send-back reads do; PrintService gates it through IPrintAccessCheck first (Company stays on).
        "ConsignmentPrintBuilder.cs", "SendBackPrintBuilder.cs", "ShipmentPrintBuilder.cs",
        // FI-D59: the payment balance check reads the account a reversal goes back through, which may since be outside the branch filter.
        "FinancialAccountRules.cs",
        // UPI QR payments: an attempt's account name is a label only; the account may since be outside the reader's branch scope (the sale itself is read through the branch filter).
        "SalesController.Upi.cs",
        // Notifications N1: the deep-link check reads the target document of another branch than the working one; access to it is checked explicitly (IBranchContext.CanAccess).
        "NotificationService.cs",
        // Global search (GS-D19): a consignment is visible to its destination branch although the shipment's source branch filter would hide the header (as ConsignmentsController.List); names only the Branch filter.
        "StockSearchProviders.cs",
        // #80: the business clock reads the time zone of a document's branch, which may be outside the caller's working branches.
        "BusinessClock.cs",
        // Payment gateway: the settlement account is looked up outside the admin's working branch so a branch-tagged account can be refused by name
        // (PG-D15/D39: company-level Bank accounts only); only its kind, branch and active flag are read.
        "PaymentGatewayConnectionService.cs",
        // R1 (D5): company-level accounts are hidden from branch-limited members but stay a transfer destination (deposit to head office): the
        // destinations list reads active BranchId NULL accounts by name only (FinancialAccountService's transfer lookup is already approved above).
        "FinancialAccountsController.cs",
        // R3c (DQ5): the markup cost basis is the company-wide newest batch (a branch run prices from the same cost), and a supplier filter reads the latest batch's purchase header of any branch
        // (names only the Branch filter, Company stays on, reads cost and ids only). The adjustment screens show the purchase number and batch label of a document the caller can read.
        "MarginPricing.cs", "BulkPriceService.cs", "PurchaseCostAdjustmentsController.cs",
        // R5a: a company user (the code company-wide and membership of every branch) approves and manages the offers of all branches, whichever branch they work in. Names only the Branch filter.
        "OfferService.cs",
    ];

    // Phase 5: auth/middleware read assignments/branches before a company context exists; they bypass "Company" with explicit CompanyId predicates.
    // Phase 7: effective permissions are loaded by membership id before/outside the request company (login/refresh/switch) and the handler resolves the company's default branch.
    private static readonly string[] CompanyBypassWithPredicate = ["AuthService.cs", "CompanyContextMiddleware.cs", "EffectivePermissionService.cs", "PermissionAuthorizationHandler.cs",
        "PasswordResetRequestService.cs"];

    // Phase 6: platform sessions carry no company context; PlatformService reads company-owned rows with explicit CompanyId grouping/predicates.
    // Phase 7: platform reference-data endpoints (units/currencies) read in-use flags across every company's BusinessSettings; CurrencyService refuses deactivating any company's base currency.
    private static readonly string[] PlatformBypass = ["PlatformService.cs",
        // Global search (GS-D12): the platform console toggles a company's feature switches with an explicit CompanyId predicate; company requests read their own cached flags the same way.
        "CompanyFeatureService.cs", "PlatformReferenceDataController.cs", "CurrencyService.cs",
        // Notifications N4: the cleanup / scheduled-release job is a platform job across every company (no request, no company context); it names only the Company filter.
        "NotificationMaintenance.cs",
        // Notifications N5: a browser push endpoint belongs to one user in one company; registering it deletes the same endpoint's rows of other companies (names only the Company filter; deletes only).
        "PushSubscriptionService.cs",
        // Payment gateway: the platform console overview, the anonymous webhook (company resolved from the connection id in the URL) and the maintenance job work across
        // companies with no company context; each names only the Company filter and carries its own company ids (GatewaySupport.CompanyFilter).
        "GatewaySupport.cs", "PaymentGatewayPlatformService.cs", "GatewayWebhookService.cs", "PaymentGatewayJob.cs"];

    private static string SrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Sellora.Infrastructure"))) dir = dir.Parent;
        return dir is null ? throw new DirectoryNotFoundException("backend/src not found from " + AppContext.BaseDirectory)
                           : Path.Combine(dir.FullName, "src");
    }

    [Fact]
    public void ProductionSource_IgnoreQueryFilters_OnlyInApprovedBypassFiles()
    {
        var offenders = Directory.EnumerateFiles(SrcRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllLines(f).Any(l => l.Contains("IgnoreQueryFilters") && !l.TrimStart().StartsWith("//") && !l.TrimStart().StartsWith("///")))
            .Select(Path.GetFileName)
            .Where(n => !Approved.Contains(n) && !BranchBypass.Contains(n) && !CompanyBypassWithPredicate.Contains(n) && !PlatformBypass.Contains(n))
            .ToList();

        Assert.True(offenders.Count == 0, "IgnoreQueryFilters is a tenant bypass; unapproved use in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ProductionSource_BranchBypassFiles_NeverBypassTheCompanyFilter()
    {
        foreach (var file in Directory.EnumerateFiles(SrcRoot(), "*.cs", SearchOption.AllDirectories).Where(f => BranchBypass.Contains(Path.GetFileName(f))))
        {
            var lines = File.ReadAllLines(file).Where(l => l.Contains("IgnoreQueryFilters") && !l.TrimStart().StartsWith("//")).ToList();
            Assert.NotEmpty(lines);
            foreach (var line in lines)
                Assert.True(line.Contains("BranchQueryFilter.Name") || line.Contains("BranchBypass"),
                    $"{Path.GetFileName(file)}: a Phase 5 bypass must name only the Branch filter: {line.Trim()}");
        }
    }

    [Fact]
    public void ProductionSource_Phase7CompanyBypassFiles_NameOnlyTheCompanyFilterAndKeepAnExplicitCompanyPredicate()
    {
        foreach (var name in new[] { "EffectivePermissionService.cs" }) // Phase 01: the handler no longer looks up the default branch (the middleware resolves ActiveBranchId)
        {
            var file = Directory.EnumerateFiles(SrcRoot(), name, SearchOption.AllDirectories).Single();
            var lines = File.ReadAllLines(file);
            var bypasses = lines.Where(l => l.Contains("IgnoreQueryFilters") && !l.TrimStart().StartsWith("//") && !l.TrimStart().StartsWith("///")).ToList();
            Assert.NotEmpty(bypasses);
            foreach (var line in bypasses)
                Assert.True(line.Contains("CompanyFilter") || line.Contains("CompanyQueryFilter.Name"), $"{name}: a Phase 7 bypass must name only the Company filter: {line.Trim()}");
            Assert.Contains(lines, l => l.Contains("CompanyId ==") || l.Contains("== cid"));
        }
    }
}
