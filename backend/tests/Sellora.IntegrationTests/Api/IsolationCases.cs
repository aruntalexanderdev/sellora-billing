using Sellora.Api.Contracts;
using Sellora.Domain.Entities;

namespace Sellora.IntegrationTests.Api;

/// <summary>A GET that must show only the caller's company. <paramref name="Detail"/>: the other company's id must answer 404.</summary>
public sealed record ReadCase(string Action, Func<Ids, string> Route, bool Detail = false, bool ShowsRowIds = true, bool EmptyIsNotFound = false);

/// <summary>A mutating request from one company that names the OTHER company's ids; the API must refuse (400/404) and change nothing.</summary>
public sealed record WriteCase(string Action, string Scenario, HttpMethod Method, Func<Ids, Ids, (string Route, object? Body)> Build);

/// <summary>
/// The isolation table (design T6). Every controller action must appear here or in <see cref="PlatformActions"/> /
/// <see cref="CoveredElsewhere"/>; <c>CompanyIsolationApiTests.EveryControllerAction_IsInTheIsolationTableOrPlatformAllowlist</c> enforces it,
/// so a new endpoint cannot ship without an isolation decision.
/// </summary>
public static class IsolationCases
{
    /// <summary>Set on the pen base unit of BOTH companies by <see cref="IsolationWorld"/>.</summary>
    public const string SharedBarcode = "8901234500001";

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public static readonly ReadCase[] Reads =
    [
        new("BranchesController.List", _ => "/api/v1/branches?includeInactive=true"),
        new("BranchesController.Get", i => $"/api/v1/branches/{i.BranchId}", Detail: true),
        new("BranchesController.Accessible", _ => "/api/v1/branches/accessible"),
        new("StockLocationsController.List", _ => "/api/v1/stock-locations?includeInactive=true"),
        new("StockLocationsController.Get", i => $"/api/v1/stock-locations/{i.LocationId}", Detail: true),
        new("WarehousesController.List", _ => "/api/v1/warehouses?includeInactive=true"),
        new("WarehousesController.Get", i => $"/api/v1/warehouses/{i.WarehouseId}", Detail: true),
        new("VehiclesController.List", _ => "/api/v1/vehicles?includeInactive=true"),
        new("VehiclesController.Get", i => $"/api/v1/vehicles/{i.VehicleId}", Detail: true),
        new("ProductsController.List", _ => "/api/v1/products"),
        new("ProductsController.Get", i => $"/api/v1/products/{i.ProductId}", Detail: true),
        new("SuppliersController.List", _ => "/api/v1/suppliers"),
        new("SuppliersController.Get", i => $"/api/v1/suppliers/{i.SupplierId}", Detail: true),
        new("CustomersController.List", _ => "/api/v1/customers"),
        new("CustomersController.Get", i => $"/api/v1/customers/{i.CustomerId}", Detail: true),
        new("TaxesController.List", _ => "/api/v1/taxes"),
        // TP-1 tax profiles
        new("TaxProfilesController.List", _ => "/api/v1/tax-profiles?includeInactive=true"),
        new("TaxProfilesController.Get", i => $"/api/v1/tax-profiles/{i.TaxProfileId}", Detail: true),
        new("TaxComponentsController.List", _ => "/api/v1/tax-components?includeInactive=true"),
        new("TaxComponentsController.Get", i => $"/api/v1/tax-components/{i.TaxComponentId}", Detail: true),
        new("TaxAssignmentsController.Tree", i => $"/api/v1/tax-assignments?countryId={i.CountryId}"),
        new("TaxAssignmentsController.Resolve", i => $"/api/v1/tax-assignments/resolve?countryId={i.CountryId}&productId={i.ProductId}"),
        new("ExpenseCategoriesController.List", _ => "/api/v1/expense-categories"),
        new("ExpensesController.List", _ => "/api/v1/expenses"),
        new("ExpensesController.Get", i => $"/api/v1/expenses/{i.ExpenseId}", Detail: true),
        new("FinancialAccountsController.List", _ => "/api/v1/financial-accounts"),
        new("FinancialAccountsController.Options", _ => "/api/v1/financial-accounts/options"),
        // R1 (D5): head-office accounts offered to branch-limited members only; the admins used here work in every branch, so the list is empty by design.
        // The cross-company leak check still runs; the content for a branch-limited member is covered by FinancialLedgerVisibilityTests.
        new("FinancialAccountsController.TransferDestinations", _ => "/api/v1/financial-accounts/transfer-destinations", ShowsRowIds: false),
        new("FinancialAccountsController.Get", i => $"/api/v1/financial-accounts/{i.AccountId}", Detail: true),
        new("FinancialAccountsController.Statement", i => $"/api/v1/financial-accounts/{i.AccountId}/statement", Detail: true),
        new("FinancialTransactionsController.List", _ => "/api/v1/financial-transactions", ShowsRowIds: false), // items are empty today: see FinancialTransactionsList_ItemsMatchTheReportedTotal
        new("PurchasesController.List", _ => "/api/v1/purchases"),
        new("PurchasesController.Get", i => $"/api/v1/purchases/{i.PurchaseId}", Detail: true),
        new("PurchaseReturnsController.List", _ => "/api/v1/purchase-returns"),
        new("PurchaseReturnsController.Get", i => $"/api/v1/purchase-returns/{i.PurchaseReturnId}", Detail: true),
        new("SalesController.List", _ => "/api/v1/sales"),
        new("SalesController.Get", i => $"/api/v1/sales/{i.SaleId}", Detail: true),
        // UPI QR: no attempts are seeded, so the own list is empty (not vacuous-checked); the other company's sale must answer 404.
        new("SalesController.ListUpiAttempts", i => $"/api/v1/sales/{i.SaleId}/upi-attempts", Detail: true, ShowsRowIds: false),
        new("SalesController.Catalog", _ => "/api/v1/sales/catalog"),
        new("SalesController.CatalogByBarcode", _ => $"/api/v1/sales/catalog/by-barcode/{SharedBarcode}"),
        // Global search (GS-D5, AC2, AC24): both companies hold the same document numbers and are enabled for the feature (IsolationWorld); a "0001" search shows only the caller's rows and never an id of the other company.
        new("SearchController.Search", _ => "/api/v1/search?q=0001"),
        new("SalesReturnsController.List", _ => "/api/v1/sales-returns"),
        new("SalesReturnsController.Get", i => $"/api/v1/sales-returns/{i.SalesReturnId}", Detail: true),
        new("StockAdjustmentsController.List", _ => "/api/v1/stock-adjustments"),
        new("StockAdjustmentsController.Get", i => $"/api/v1/stock-adjustments/{i.AdjustmentId}", Detail: true),
        new("ExchangeRatesController.List", _ => "/api/v1/exchange-rates"),
        new("ExchangeRatesController.Get", i => $"/api/v1/exchange-rates/{i.ExchangeRateId}", Detail: true),
        new("PricingController.List", _ => "/api/v1/pricing"),
        new("PricingController.List", _ => "/api/v1/pricing?level=Wholesale"),
        new("PriceLevelsController.List", _ => "/api/v1/price-levels", ShowsRowIds: false),
        // R3c margin tools: no rule, run, adjustment or variance is seeded, so the own lists are empty (the cross-company leak check still runs); the price-change report reads the seeded price rows.
        new("OffersController.List", _ => "/api/v1/offers"),
        new("OffersController.Items", _ => "/api/v1/offers/items?search=pen", ShowsRowIds: true),
        new("OffersController.Get", i => $"/api/v1/offers/{i.OfferId}", Detail: true),
        new("MarkupRulesController.List", _ => "/api/v1/markup-rules", ShowsRowIds: false),
        new("PricingBulkController.List", _ => "/api/v1/pricing/bulk", ShowsRowIds: false),
        new("PurchaseChargeTypesController.List", _ => "/api/v1/purchase-charge-types?includeInactive=true", ShowsRowIds: false),
        new("PurchaseCostAdjustmentsController.List", _ => "/api/v1/purchase-cost-adjustments", ShowsRowIds: false),
        new("PurchaseCostAdjustmentsController.ListForPurchase", i => $"/api/v1/purchases/{i.PurchaseId}/cost-adjustments", Detail: true, ShowsRowIds: false),
        new("ReportsController.PriceChanges", _ => $"/api/v1/reports/price-changes?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today.AddDays(1):yyyy-MM-dd}"),
        new("ReportsController.CostVariances", _ => "/api/v1/reports/cost-variances", ShowsRowIds: false),
        new("ProductBranchSettingsController.List", i => $"/api/v1/products/{i.ProductId}/branch-settings", Detail: true),
        new("PricingController.History", i => $"/api/v1/pricing/{i.ProductUnitId}/history", Detail: true, EmptyIsNotFound: true),
        new("StockController.Overview", _ => "/api/v1/stock/overview"),
        new("StockController.Detail", i => $"/api/v1/stock/{i.ProductId}", Detail: true),
        new("StockController.BatchConsumptions", i => $"/api/v1/stock/batches/{i.BatchId}/consumptions", Detail: true),
        new("SettingsController.Get", _ => "/api/v1/settings"),
        // print-documents P1: a print of the other company's invoice, its print log and its branch's effective print settings are 404 (company filter).
        new("PrintController.Options", i => $"/api/v1/print/sales-invoice/{i.SaleId}/options", Detail: true, ShowsRowIds: false),
        new("PrintController.Logs", i => $"/api/v1/print/logs?docType=sales-invoice&documentId={i.SaleId}", Detail: true, ShowsRowIds: false),
        new("PrintSettingsController.Get", _ => "/api/v1/print-settings", ShowsRowIds: false),
        new("PrintSettingsController.Effective", i => $"/api/v1/print-settings/effective?branchId={i.BranchId}", Detail: true, ShowsRowIds: false),
        // PD-D59: what a branch inherits (the company's effective settings) - the other company's branch is 404.
        new("PrintSettingsController.Inherited", i => $"/api/v1/print-settings/inherited?branchId={i.BranchId}", Detail: true, ShowsRowIds: false),
        new("DashboardController.Get", _ => "/api/v1/dashboard", ShowsRowIds: false),
        // R4: widget endpoints and the caller's own layout. The recent lists show document ids, so they keep the row-id check.
        new("DashboardController.GetLayout", _ => "/api/v1/dashboard/layout", ShowsRowIds: false),
        new("DashboardController.TodaySales", _ => "/api/v1/dashboard/widgets/today-sales", ShowsRowIds: false),
        new("DashboardController.TodayPurchases", _ => "/api/v1/dashboard/widgets/today-purchases", ShowsRowIds: false),
        new("DashboardController.StockValue", _ => "/api/v1/dashboard/widgets/stock-value", ShowsRowIds: false),
        new("DashboardController.CustomerDue", _ => "/api/v1/dashboard/widgets/customer-due", ShowsRowIds: false),
        new("DashboardController.LowStock", _ => "/api/v1/dashboard/widgets/low-stock"),
        new("DashboardController.RecentSales", _ => "/api/v1/dashboard/widgets/recent-sales"),
        new("DashboardController.RecentPurchases", _ => "/api/v1/dashboard/widgets/recent-purchases"),
        new("DashboardController.AboveMrpSales", _ => "/api/v1/dashboard/widgets/above-mrp-sales", ShowsRowIds: false),
        new("DashboardController.CostVariance", _ => "/api/v1/dashboard/widgets/cost-variance", ShowsRowIds: false),
        new("ReportsController.CurrentStock", _ => "/api/v1/reports/current-stock"),
        new("ReportsController.CurrentStockCategories", _ => "/api/v1/reports/current-stock/categories", ShowsRowIds: false),
        new("ReportsController.StockMovement", _ => "/api/v1/reports/stock-movement"),
        new("ReportsController.Purchases", _ => "/api/v1/reports/purchases"),
        new("ReportsController.Sales", _ => "/api/v1/reports/sales"),
        new("ReportsController.ProfitSummary", _ => "/api/v1/reports/profit-summary", ShowsRowIds: false),
        new("ReportsController.AboveMrpSales", _ => "/api/v1/reports/above-mrp-sales", ShowsRowIds: false), // R3a: no above-MRP line is seeded, so the own list is empty
        // print-documents P4a: report print (browser model and PDF); the model carries names, not row ids.
        new("ReportPrintController.Sales", _ => "/api/v1/reports/print/sales", ShowsRowIds: false),
        new("ReportPrintController.SalesPdf", _ => "/api/v1/reports/print/sales/pdf", ShowsRowIds: false),
        new("ReportPrintController.CurrentStock", _ => "/api/v1/reports/print/current-stock", ShowsRowIds: false),
        new("ReportPrintController.CurrentStockPdf", _ => "/api/v1/reports/print/current-stock/pdf", ShowsRowIds: false),
        new("ReportPrintController.Profit", _ => "/api/v1/reports/print/profit", ShowsRowIds: false),
        new("ReportPrintController.ProfitPdf", _ => "/api/v1/reports/print/profit/pdf", ShowsRowIds: false),
        new("ReportPrintController.GstSummary", _ => $"/api/v1/reports/print/gst-summary?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ReportPrintController.GstSummaryPdf", _ => $"/api/v1/reports/print/gst-summary/pdf?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ReportPrintController.CustomerOutstanding", _ => "/api/v1/reports/print/customer-outstanding", ShowsRowIds: false),
        new("ReportPrintController.CustomerOutstandingPdf", _ => "/api/v1/reports/print/customer-outstanding/pdf", ShowsRowIds: false),
        new("ReportPrintController.Purchases", _ => "/api/v1/reports/print/purchases", ShowsRowIds: false),
        new("ReportPrintController.PurchasesPdf", _ => "/api/v1/reports/print/purchases/pdf", ShowsRowIds: false),
        new("ReportPrintController.StockMovement", _ => "/api/v1/reports/print/stock-movement", ShowsRowIds: false),
        new("ReportPrintController.StockMovementPdf", _ => "/api/v1/reports/print/stock-movement/pdf", ShowsRowIds: false),
        new("ReportPrintController.HsnSummary", _ => $"/api/v1/reports/print/hsn-summary?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ReportPrintController.HsnSummaryPdf", _ => $"/api/v1/reports/print/hsn-summary/pdf?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ReportPrintController.VatSummary", _ => $"/api/v1/reports/print/vat-summary?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ReportPrintController.VatSummaryPdf", _ => $"/api/v1/reports/print/vat-summary/pdf?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ReportPrintController.PurchasePayments", _ => "/api/v1/reports/print/purchase-payments", ShowsRowIds: false),
        new("ReportPrintController.PurchasePaymentsPdf", _ => "/api/v1/reports/print/purchase-payments/pdf", ShowsRowIds: false),
        new("ReportPrintController.SalesPayments", _ => "/api/v1/reports/print/sales-payments", ShowsRowIds: false),
        new("ReportPrintController.SalesPaymentsPdf", _ => "/api/v1/reports/print/sales-payments/pdf", ShowsRowIds: false),
        new("ReportPrintController.SupplierOutstanding", _ => "/api/v1/reports/print/supplier-outstanding", ShowsRowIds: false),
        new("ReportPrintController.SupplierOutstandingPdf", _ => "/api/v1/reports/print/supplier-outstanding/pdf", ShowsRowIds: false),
        new("ReportPrintController.Expenses", _ => "/api/v1/reports/print/expenses", ShowsRowIds: false),
        new("ReportPrintController.ExpensesPdf", _ => "/api/v1/reports/print/expenses/pdf", ShowsRowIds: false),
        new("ReportPrintController.CashFlow", _ => "/api/v1/reports/print/cash-flow", ShowsRowIds: false),
        new("ReportPrintController.CashFlowPdf", _ => "/api/v1/reports/print/cash-flow/pdf", ShowsRowIds: false),
        new("ReportPrintController.CashBank", _ => "/api/v1/reports/print/cash-bank", ShowsRowIds: false),
        new("ReportPrintController.CashBankPdf", _ => "/api/v1/reports/print/cash-bank/pdf", ShowsRowIds: false),
        new("ReportPrintController.PaymentMethods", _ => "/api/v1/reports/print/payment-methods", ShowsRowIds: false),
        new("ReportPrintController.PaymentMethodsPdf", _ => "/api/v1/reports/print/payment-methods/pdf", ShowsRowIds: false),
        new("AccountsReportsController.PurchasePayments", _ => "/api/v1/reports/accounts/purchase-payments"),
        new("AccountsReportsController.SalesPayments", _ => "/api/v1/reports/accounts/sales-payments", ShowsRowIds: false),
        new("AccountsReportsController.SupplierOutstanding", _ => "/api/v1/reports/accounts/supplier-outstanding"),
        new("AccountsReportsController.CustomerOutstanding", _ => "/api/v1/reports/accounts/customer-outstanding"),
        new("AccountsReportsController.Expenses", _ => "/api/v1/reports/accounts/expenses"),
        new("AccountsReportsController.CashFlow", _ => "/api/v1/reports/accounts/cash-flow", ShowsRowIds: false),
        new("AccountsReportsController.CashBank", _ => "/api/v1/reports/accounts/cash-bank"),
        new("AccountsReportsController.PaymentMethods", _ => "/api/v1/reports/accounts/payment-methods", ShowsRowIds: false),
        new("GovernanceController.Members", _ => "/api/v1/governance/members?includeEnded=true"),
        new("GovernanceController.Events", _ => "/api/v1/governance/events?pageSize=100", ShowsRowIds: false),
        // Phase 7: roles and assignments are company-owned.
        new("RolesController.List", _ => "/api/v1/roles"),
        new("RolesController.Get", i => $"/api/v1/roles/{i.RoleId}", Detail: true),
        // R2: the seeded roles have no history yet, so the own response lists no rows; the other company's role is still 404 (Detail).
        new("RolesController.History", i => $"/api/v1/roles/{i.RoleId}/history", Detail: true, ShowsRowIds: false),
        new("RoleAssignmentsController.Get", i => $"/api/v1/users/{i.UserId}/roles", Detail: true),
        new("RoleAssignmentsController.Members", i => $"/api/v1/branches/{i.BranchId}/members", Detail: true, ShowsRowIds: false),
        // TP-5a tax reports: company-scoped aggregates over the caller's branches (no row ids in the payload); a foreign branchId and a period holding only the other company's documents are
        // probed by CompanyIsolationApiTests.TaxReports_*.
        new("TaxReportsController.GstSummary", _ => $"/api/v1/reports/tax/gst-summary?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("TaxReportsController.HsnSummary", _ => $"/api/v1/reports/tax/hsn-summary?direction=Sales&dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("TaxReportsController.HsnSummary", _ => $"/api/v1/reports/tax/hsn-summary?direction=Purchases&dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("TaxReportsController.VatSummary", _ => $"/api/v1/reports/tax/vat-summary?dateFrom={Today.AddDays(-30):yyyy-MM-dd}&dateTo={Today:yyyy-MM-dd}", ShowsRowIds: false),
        new("ExchangeRatesController.Resolve", i => $"/api/v1/exchange-rates/resolve?currencyId={i.CurrencyId}&date={Today:yyyy-MM-dd}", ShowsRowIds: false),
    ];

    private static SaveOfferRequest Offer(OfferTargetRequest target, Guid branch) =>
        new("Isolation", OfferKind.LinePercent, 10m, new DateTime(2026, 12, 26), new DateTime(2099, 1, 1), [target], BranchIds: [branch], Version: 1);

    private static UpsertProductUnitRequest EachUnit(Ids i) =>
        new(null, i.BaseUnitId, null, 1m, "Each", null);

    private static CreatePurchaseLineRequest PurchaseLine(Ids product) =>
        new(product.ProductId, product.ProductUnitId, 1m, 5m, 0, 0);

    private static CreateSaleLineRequest SaleLine(Ids product) =>
        new(product.ProductId, product.ProductUnitId, 1m, 10m, 0);

    private static HttpMethod Post => HttpMethod.Post;
    private static HttpMethod Put => HttpMethod.Put;
    private static HttpMethod Delete => HttpMethod.Delete;

    public static readonly WriteCase[] Writes =
    [
        new("BranchesController.Update", "other company's branch", Put, (own, other) =>
            ($"/api/v1/branches/{other.BranchId}", new UpdateBranchRequest("Hijacked", null, null, null, null, null, null, null))),
        new("BranchesController.SetStatus", "other company's branch", Post, (own, other) =>
            ($"/api/v1/branches/{other.BranchId}/status", new SetStatusRequest(false, "test"))),
        new("WarehousesController.Update", "other company's warehouse", Put, (own, other) =>
            ($"/api/v1/warehouses/{other.WarehouseId}", new UpdateWarehouseRequest("Hijacked"))),
        new("WarehousesController.SetStatus", "other company's warehouse", Post, (own, other) =>
            ($"/api/v1/warehouses/{other.WarehouseId}/status", new SetStatusRequest(false, "test"))),
        new("WarehousesController.Create", "other company's branch", Post, (own, other) =>
            ("/api/v1/warehouses", new CreateWarehouseRequest("ISO-X", "Cross branch", other.BranchId))),
        new("VehiclesController.Update", "other company's vehicle", Put, (own, other) =>
            ($"/api/v1/vehicles/{other.VehicleId}", new UpdateVehicleRequest("Hijacked", "Van", null))),
        new("VehiclesController.Update", "own vehicle assigned to other company's branch", Put, (own, other) =>
            ($"/api/v1/vehicles/{own.VehicleId}", new UpdateVehicleRequest("Isolation van", "Van", other.BranchId))),
        new("VehiclesController.SetStatus", "other company's vehicle", Post, (own, other) =>
            ($"/api/v1/vehicles/{other.VehicleId}/status", new SetStatusRequest(false, "test"))),
        new("VehiclesController.Create", "other company's branch", Post, (own, other) =>
            ("/api/v1/vehicles", new CreateVehicleRequest("ISO-X", "Cross branch", "Van", other.BranchId))),
        new("StockController.CorrectBatchMrp", "other company's batch", Put, (own, other) =>
            ($"/api/v1/stock/batches/{other.BatchId}/mrp", new CorrectBatchMrpRequest(own.ProductUnitId, 10m, "test"))),
        new("ProductsController.Create", "other company's tax profile", Post, (own, other) =>
            ("/api/v1/products", new UpsertProductRequest("ISO-1", "Isolation", null, null, own.BaseUnitId, 0m, [EachUnit(own)], SalesTaxProfileId: other.TaxProfileId))),
        new("ProductsController.Update", "own product with other company's tax profile", Put, (own, other) =>
            ($"/api/v1/products/{own.ProductId}", new UpsertProductRequest("STN-PEN", "Pen", null, null, own.BaseUnitId, 0m, [EachUnit(own) with { Id = own.ProductUnitId }], SalesTaxProfileId: other.TaxProfileId))),
        new("ProductsController.Update", "other company's product", Put, (own, other) =>
            ($"/api/v1/products/{other.ProductId}", new UpsertProductRequest("STN-PEN", "Hijacked", null, null, own.BaseUnitId, 0m, [EachUnit(own)]))),
        new("ProductsController.SetActive", "other company's product", Post, (own, other) =>
            ($"/api/v1/products/{other.ProductId}/status", new SetActiveRequest(false))),
        // TP-2: a read-only POST; naming the other company's product or supplier must be refused like any other cross-company id
        new("TaxPreviewController.Preview", "other company's product and unit", Post, (own, other) =>
            ("/api/v1/tax/preview", new TaxDocumentPreviewRequest(TaxDirection.Sale, null, Today, null, null, null, null, [new TaxPreviewLineRequest(other.ProductId, other.ProductUnitId, 1m, 10m)]))),
        new("TaxPreviewController.Preview", "other company's supplier", Post, (own, other) =>
            ("/api/v1/tax/preview", new TaxDocumentPreviewRequest(TaxDirection.Purchase, other.SupplierId, Today, null, null, null, null, [new TaxPreviewLineRequest(own.ProductId, own.ProductUnitId, 1m, 10m)]))),
        // R5a: the POS cart preview is a read-only POST too
        new("SalesPreviewController.Preview", "other company's customer", Post, (own, other) =>
            ("/api/v1/sales/preview", new SalePreviewRequest(other.CustomerId, Today, [new SalePreviewLineRequest(own.ProductId, own.ProductUnitId, 1m, 10m, 0m)]))),
        new("SalesPreviewController.Preview", "other company's product and unit", Post, (own, other) =>
            ("/api/v1/sales/preview", new SalePreviewRequest(own.CustomerId, Today, [new SalePreviewLineRequest(other.ProductId, other.ProductUnitId, 1m, 10m, 0m)]))),
        new("ProductsController.Delete", "other company's product", Delete, (own, other) =>
            ($"/api/v1/products/{other.ProductId}", null)),
        new("ProductsController.PreviewUnits", "other company's product", Post, (own, other) =>
            ("/api/v1/products/unit-preview", new UnitPreviewRequest(other.ProductId, own.BaseUnitId, [EachUnit(own)]))),
        new("SuppliersController.Update", "other company's supplier", Put, (own, other) =>
            ($"/api/v1/suppliers/{other.SupplierId}", new UpsertSupplierRequest("Hijacked", null, null, null, own.CurrencyId))),
        new("SuppliersController.SetActive", "other company's supplier", Post, (own, other) =>
            ($"/api/v1/suppliers/{other.SupplierId}/status", new SetActiveRequest(false))),
        new("CustomersController.Update", "other company's customer", Put, (own, other) =>
            ($"/api/v1/customers/{other.CustomerId}", new UpsertCustomerRequest("Hijacked", null, null))),
        new("CustomersController.SetActive", "other company's customer", Post, (own, other) =>
            ($"/api/v1/customers/{other.CustomerId}/status", new SetActiveRequest(false))),
        new("TaxProfilesController.Update", "other company's profile", Put, (own, other) =>
            ($"/api/v1/tax-profiles/{other.TaxProfileId}", new UpdateTaxProfileRequest("HIJACK", "Hijacked"))),
        new("TaxProfilesController.AddVersion", "other company's profile", Post, (own, other) =>
            ($"/api/v1/tax-profiles/{other.TaxProfileId}/versions", new AddTaxVersionRequest(Today, []))),
        new("TaxProfilesController.SetActive", "other company's profile", Post, (own, other) =>
            ($"/api/v1/tax-profiles/{other.TaxProfileId}/status", new SetActiveRequest(false))),
        new("TaxProfilesController.Create", "other company's country-less profile", Post, (own, other) =>
            ("/api/v1/tax-profiles", new CreateTaxProfileRequest(Guid.NewGuid(), "ISO-X", "Isolation profile", TaxRegime.Gst, TaxTreatment.Exempt))),
        new("TaxComponentsController.Create", "unknown country", Post, (own, other) =>
            ("/api/v1/tax-components", new CreateTaxComponentRequest(Guid.NewGuid(), "ISO-X", "Isolation component", TaxComponentKind.Other, TaxCalculationMethod.Percent))),
        new("TaxComponentsController.Update", "other company's component", Put, (own, other) =>
            ($"/api/v1/tax-components/{other.TaxComponentId}", new UpdateTaxComponentRequest("HIJACK", "Hijacked", TaxComponentKind.Other, TaxCalculationMethod.Percent))),
        new("TaxComponentsController.SetActive", "other company's component", Post, (own, other) =>
            ($"/api/v1/tax-components/{other.TaxComponentId}/status", new SetActiveRequest(false))),
        new("TaxAssignmentsController.Upsert", "other company's profile", Put, (own, other) =>
            ("/api/v1/tax-assignments", new UpsertTaxAssignmentRequest(TaxScope.Company, null, own.CountryId, other.TaxProfileId, null))),
        new("TaxAssignmentsController.Upsert", "other company's product", Put, (own, other) =>
            ("/api/v1/tax-assignments", new UpsertTaxAssignmentRequest(TaxScope.Product, other.ProductId, own.CountryId, own.TaxProfileId, null))),
        new("TaxAssignmentsController.Delete", "other company's assignment", Delete, (own, other) =>
            ($"/api/v1/tax-assignments/{other.TaxAssignmentId}", null)),
        new("ExpenseCategoriesController.Rename", "other company's category", Put, (own, other) =>
            ($"/api/v1/expense-categories/{other.CategoryId}", new UpsertExpenseCategoryRequest("Hijacked"))),
        new("ExpenseCategoriesController.SetActive", "other company's category", Post, (own, other) =>
            ($"/api/v1/expense-categories/{other.CategoryId}/status", new SetActiveRequest(false))),
        new("ExpensesController.Create", "other company's category", Post, (own, other) =>
            ("/api/v1/expenses", new CreateExpenseRequest(other.CategoryId, Today, own.CurrencyId, 10m, PaymentMethod.Cash, null, null))),
        new("ExpensesController.Create", "other company's account", Post, (own, other) =>
            ("/api/v1/expenses", new CreateExpenseRequest(own.CategoryId, Today, own.CurrencyId, 10m, PaymentMethod.Cash, null, null, other.AccountId))),
        new("ExpensesController.Update", "other company's expense", Put, (own, other) =>
            ($"/api/v1/expenses/{other.ExpenseId}", new UpdateExpenseRequest(own.CategoryId, "x", "y"))),
        new("ExpensesController.Update", "own expense moved to other company's category", Put, (own, other) =>
            ($"/api/v1/expenses/{own.ExpenseId}", new UpdateExpenseRequest(other.CategoryId, "x", "y"))),
        new("ExpensesController.Cancel", "other company's expense", Post, (own, other) =>
            ($"/api/v1/expenses/{other.ExpenseId}/cancel", new CancelExpenseRequest("no"))),
        new("FinancialAccountsController.Update", "other company's account", Put, (own, other) =>
            ($"/api/v1/financial-accounts/{other.AccountId}", new UpdateFinancialAccountRequest("Hijacked", null))),
        new("FinancialAccountsController.SetActive", "other company's account", Post, (own, other) =>
            ($"/api/v1/financial-accounts/{other.AccountId}/status", new SetActiveRequest(false))),
        new("FinancialAccountsController.Transfer", "to other company's account", Post, (own, other) =>
            ("/api/v1/financial-accounts/transfers", new TransferRequest(own.AccountId, other.AccountId, 1m, Today, null))),
        new("FinancialAccountsController.Transfer", "from other company's account", Post, (own, other) =>
            ("/api/v1/financial-accounts/transfers", new TransferRequest(other.AccountId, own.AccountId, 1m, Today, null))),
        new("FinancialAccountsController.Fund", "other company's account", Post, (own, other) =>
            ($"/api/v1/financial-accounts/{other.AccountId}/fundings", new FundingRequest(FundingSource.Loan, 1m, Today, null, null, null, null, null))),
        new("FinancialAccountsController.Reconcile", "other company's account", Post, (own, other) =>
            ($"/api/v1/financial-accounts/{other.AccountId}/reconcile", new ReconcileRequest([Guid.NewGuid()]))),
        new("FinancialAccountsController.Unreconcile", "other company's account", Post, (own, other) =>
            ($"/api/v1/financial-accounts/{other.AccountId}/unreconcile", new ReconcileRequest([Guid.NewGuid()]))),
        new("PurchasesController.Create", "other company's supplier", Post, (own, other) =>
            ("/api/v1/purchases", new CreatePurchaseRequest(other.SupplierId, Today, null, null, PaymentMethod.Cash, 0m, [PurchaseLine(own)]))),
        new("PurchasesController.Create", "other company's product and unit", Post, (own, other) =>
            ("/api/v1/purchases", new CreatePurchaseRequest(own.SupplierId, Today, null, null, PaymentMethod.Cash, 0m, [PurchaseLine(other)]))),
        new("PurchasesController.Create", "other company's account", Post, (own, other) =>
            ("/api/v1/purchases", new CreatePurchaseRequest(own.SupplierId, Today, null, null, PaymentMethod.Cash, 10m, [PurchaseLine(own)], other.AccountId))),
        new("PurchasesController.UpdateHeader", "other company's purchase", Put, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}", new UpdatePurchaseHeaderRequest("x", "y"))),
        new("PurchasesController.AddPayment", "other company's purchase", Post, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}/payments", new AddPurchasePaymentRequest(1m, PaymentMethod.Cash, 0m))),
        new("PurchasesController.AddRefund", "other company's purchase", Post, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}/refunds", new AddPurchaseRefundRequest(1m, PaymentMethod.Cash, 0m))),
        new("PurchasesController.ReversePayment", "other company's purchase", Post, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}/payments/{Guid.NewGuid()}/reverse", new ReversePaymentRequest("x"))),
        new("PurchasesController.Cancel", "other company's purchase", Post, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}/cancel", null)),
        new("PurchasesController.Create", "other company's charge type (R3c)", Post, (own, other) =>
            ("/api/v1/purchases", new CreatePurchaseRequest(own.SupplierId, Today, null, null, PaymentMethod.Cash, 0m, [PurchaseLine(own)],
                Charges: [new PurchaseChargeRequest(other.ChargeTypeId, 5m)]))),
        // R3c margin tools: a foreign purchase, adjustment, rule, run or category is a 404 / 400 and nothing changes.
        new("PurchaseCostAdjustmentsController.Preview", "other company's purchase", Post, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}/cost-adjustments/preview", new CostAdjustmentRequest(Today, "x", [new PurchaseChargeRequest(own.ChargeTypeId, 5m)]))),
        new("PurchaseCostAdjustmentsController.Create", "other company's purchase", Post, (own, other) =>
            ($"/api/v1/purchases/{other.PurchaseId}/cost-adjustments", new CostAdjustmentRequest(Today, "x", [new PurchaseChargeRequest(own.ChargeTypeId, 5m)]))),
        new("PurchaseCostAdjustmentsController.Create", "other company's charge type", Post, (own, other) =>
            ($"/api/v1/purchases/{own.PurchaseId}/cost-adjustments", new CostAdjustmentRequest(Today, "x", [new PurchaseChargeRequest(other.ChargeTypeId, 5m)]))),
        new("PurchaseCostAdjustmentsController.Reverse", "unknown (other company's) adjustment", Post, (own, other) =>
            ($"/api/v1/purchase-cost-adjustments/{Guid.NewGuid()}/reverse", new ReverseCostAdjustmentRequest("x"))),
        // R5a offers
        new("OffersController.Create", "other company's product", Post, (own, other) =>
            ("/api/v1/offers", Offer(new OfferTargetRequest(OfferTargetType.Product, other.ProductId), own.BranchId))),
        new("OffersController.Create", "other company's category", Post, (own, other) =>
            ("/api/v1/offers", Offer(new OfferTargetRequest(OfferTargetType.Category, CategoryId: other.CategoryId), own.BranchId))),
        new("OffersController.Create", "other company's branch", Post, (own, other) =>
            ("/api/v1/offers", Offer(new OfferTargetRequest(OfferTargetType.Product, own.ProductId), other.BranchId))),
        new("OffersController.Update", "other company's offer", Put, (own, other) =>
            ($"/api/v1/offers/{other.OfferId}", Offer(new OfferTargetRequest(OfferTargetType.Product, own.ProductId), own.BranchId))),
        new("OffersController.Delete", "other company's offer", HttpMethod.Delete, (own, other) => ($"/api/v1/offers/{other.OfferId}", null)),
        new("OffersController.Submit", "other company's offer", Post, (own, other) => ($"/api/v1/offers/{other.OfferId}/submit", new OfferVersionRequest(1))),
        new("OffersController.Approve", "other company's offer", Post, (own, other) => ($"/api/v1/offers/{other.OfferId}/approve", new OfferVersionRequest(1))),
        new("OffersController.Reject", "other company's offer", Post, (own, other) => ($"/api/v1/offers/{other.OfferId}/reject", new RejectOfferRequest(1, "x"))),
        new("OffersController.Pause", "other company's offer", Post, (own, other) => ($"/api/v1/offers/{other.OfferId}/pause", new OfferVersionRequest(1))),
        new("OffersController.Resume", "other company's offer", Post, (own, other) => ($"/api/v1/offers/{other.OfferId}/resume", new OfferVersionRequest(1))),
        new("OffersController.End", "other company's offer", Post, (own, other) => ($"/api/v1/offers/{other.OfferId}/end", new OfferVersionRequest(1))),
        new("MarkupRulesController.Create", "other company's category", Post, (own, other) =>
            ("/api/v1/markup-rules", new SaveMarkupRuleRequest(other.CategoryId, null, null, 10m))),
        new("MarkupRulesController.Update", "unknown (other company's) rule", Put, (own, other) =>
            ($"/api/v1/markup-rules/{Guid.NewGuid()}", new SaveMarkupRuleRequest(own.CategoryId, null, null, 10m))),
        new("MarkupRulesController.Deactivate", "unknown (other company's) rule", HttpMethod.Delete, (own, other) =>
            ($"/api/v1/markup-rules/{Guid.NewGuid()}", null)),
        new("PricingBulkController.Preview", "other company's product", Post, (own, other) =>
            ("/api/v1/pricing/bulk/previews", new BulkPreviewRequest(PriceLevel.Retail, null, PriceChangeMethod.OverCost, 10m, null, null,
                new BulkFiltersRequest(ProductIds: [other.ProductId]), "isolation check"))),
        new("PricingBulkController.Apply", "unknown (other company's) run", Post, (own, other) =>
            ($"/api/v1/pricing/bulk/{Guid.NewGuid()}/apply", new BulkApplyRequest())),
        new("PurchaseReturnsController.Create", "other company's purchase", Post, (own, other) =>
            ("/api/v1/purchase-returns", new CreatePurchaseReturnRequest(other.PurchaseId, Today, null, [new PurchaseReturnLineRequest(other.PurchaseLineId, null, 1m)]))),
        new("PurchaseReturnsController.Create", "other company's stock location (Phase 10)", Post, (own, other) =>
            ("/api/v1/purchase-returns", new CreatePurchaseReturnRequest(own.PurchaseId, Today, null, [new PurchaseReturnLineRequest(own.PurchaseLineId, null, 1m)], StockLocationId: other.LocationId))),
        new("SalesController.Create", "other company's customer", Post, (own, other) =>
            ("/api/v1/sales", new CreateSaleRequest(other.CustomerId, Today, PaymentMethod.Cash, 0m, [SaleLine(own)]))),
        new("SalesController.Create", "other company's product and unit", Post, (own, other) =>
            ("/api/v1/sales", new CreateSaleRequest(own.CustomerId, Today, PaymentMethod.Cash, 0m, [SaleLine(other)]))),
        new("SalesController.AddPayment", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/payments", new AddSalePaymentRequest(1m, PaymentMethod.Cash, 0m))),
        new("SalesController.AddRefund", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/refunds", new AddSaleRefundRequest(1m, PaymentMethod.Cash, 0m))),
        new("SalesController.ReversePayment", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/payments/{Guid.NewGuid()}/reverse", new ReversePaymentRequest("x"))),
        new("SalesController.CreateUpiAttempt", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/upi-attempts", new CreateUpiAttemptRequest(own.AccountId, 1m))),
        // print-documents P1: printing (browser or PDF) the other company's invoice is 404 and writes no PrintLogs row; settings naming its branch,
        // logo or UPI account are refused.
        new("PrintController.Print", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/print/sales-invoice/{other.SaleId}", new { format = "A4", preview = false })),
        new("PrintController.Pdf", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/print/sales-invoice/{other.SaleId}/pdf", new { format = "A4" })),
        new("PrintController.Logo", "unknown or other company's logo", HttpMethod.Get, (own, other) =>
            ($"/api/v1/print/logos/{Guid.NewGuid()}", null)),
        new("PrintSettingsController.PutCompany", "other company's UPI account", HttpMethod.Put, (own, other) =>
            ("/api/v1/print-settings/company", new { upiFinancialAccountId = other.AccountId })),
        new("PrintSettingsController.PutBranch", "other company's branch", HttpMethod.Put, (own, other) =>
            ($"/api/v1/print-settings/branches/{other.BranchId}", new { footerText = "x" })),
        new("PrintSettingsController.DeleteBranch", "other company's branch", HttpMethod.Delete, (own, other) =>
            ($"/api/v1/print-settings/branches/{other.BranchId}", null)),
        // PD-D57: previewing a draft for the other company's branch is 404 (no sample, no header of that branch); nothing is written either way.
        new("PrintSettingsController.Preview", "other company's branch", Post, (own, other) =>
            ("/api/v1/print-settings/preview", new { branchId = other.BranchId, documentType = "SalesInvoice", format = "A4", settings = new { footerText = "x" } })),
        new("PrintSettingsController.PreviewPdf", "other company's branch", Post, (own, other) =>
            ("/api/v1/print-settings/preview/pdf", new { branchId = other.BranchId, documentType = "SalesInvoice", format = "A4", settings = new { footerText = "x" } })),
        new("PrintSettingsController.DeleteLogo", "other company's branch", HttpMethod.Delete, (own, other) =>
            ($"/api/v1/print-settings/logo?branchId={other.BranchId}", null)),
        new("SalesController.CreateUpiAttempt", "other company's account", Post, (own, other) =>
            ($"/api/v1/sales/{own.SaleId}/upi-attempts", new CreateUpiAttemptRequest(other.AccountId, 1m))),
        new("SalesController.GetUpiAttempt", "other company's invoice", HttpMethod.Get, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/upi-attempts/{Guid.NewGuid()}", null)),
        new("SalesController.ConfirmUpiAttempt", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/upi-attempts/{Guid.NewGuid()}/confirm", new ConfirmUpiAttemptRequest("123456789012"))),
        new("SalesController.CancelUpiAttempt", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/upi-attempts/{Guid.NewGuid()}/cancel", null)),
        new("SalesController.Cancel", "other company's invoice", Post, (own, other) =>
            ($"/api/v1/sales/{other.SaleId}/cancel", null)),
        new("SalesReturnsController.Create", "other company's invoice", Post, (own, other) =>
            ("/api/v1/sales-returns", new CreateSaleReturnRequest(other.SaleId, Today, null, [new SaleReturnLineRequest(other.SaleLineId, null, 1m)]))),
        new("StockAdjustmentsController.Create", "other company's product and unit", Post, (own, other) =>
            ("/api/v1/stock-adjustments", new CreateStockAdjustmentRequest(other.ProductId, other.ProductUnitId, AdjustmentType.Correction, AdjustmentDirection.Increase, 1m, 5m, "x"))),
        new("PricingController.SetPrice", "other company's product unit", Put, (own, other) =>
            ($"/api/v1/pricing/{other.ProductUnitId}", new SetPriceRequest(99m))),
        // R3b: a price for a level of the other company's unit, and a branch price naming the other company's branch (400 on branchId), change nothing.
        new("PricingController.SetPrice", "other company's product unit at Wholesale", Put, (own, other) =>
            ($"/api/v1/pricing/{other.ProductUnitId}", new SetPriceRequest(99m, PriceLevel.Wholesale))),
        new("PricingController.SetPrice", "own unit with other company's branch", Put, (own, other) =>
            ($"/api/v1/pricing/{own.ProductUnitId}", new SetPriceRequest(99m, PriceLevel.Retail, other.BranchId))),
        new("PricingController.ClearPrice", "other company's product unit", Delete, (own, other) =>
            ($"/api/v1/pricing/{other.ProductUnitId}?level=Wholesale", null)),
        new("PricingController.ClearPrice", "own unit with other company's branch", Delete, (own, other) =>
            ($"/api/v1/pricing/{own.ProductUnitId}?level=Wholesale&branchId={other.BranchId}", null)),
        new("ProductBranchSettingsController.Set", "other company's product", Put, (own, other) =>
            ($"/api/v1/products/{other.ProductId}/branch-settings/{own.BranchId}", new SetProductBranchSettingRequest(5m))),
        new("ProductBranchSettingsController.Set", "own product with other company's branch", Put, (own, other) =>
            ($"/api/v1/products/{own.ProductId}/branch-settings/{other.BranchId}", new SetProductBranchSettingRequest(5m))),
        // Phase 6: governance writes naming the other company's member / user answer 404 (a foreign id is indistinguishable from an unknown one).
        new("GovernanceController.AddMember", "other company's user", Post, (own, other) =>
            ("/api/v1/governance/members", new AddGovernanceMemberRequest(other.UserId, GovernanceTitle.Director, null, "x"))),
        new("GovernanceController.ChangeTitle", "other company's member", Post, (own, other) =>
            ($"/api/v1/governance/members/{other.GovernanceMemberId}/title", new ChangeGovernanceTitleRequest(GovernanceTitle.Director, "x"))),
        new("GovernanceController.SetPermissions", "other company's member", Put, (own, other) =>
            ($"/api/v1/governance/members/{other.GovernanceMemberId}/permissions", new SetGovernancePermissionsRequest([], "x"))),
        new("GovernanceController.End", "other company's member", Post, (own, other) =>
            ($"/api/v1/governance/members/{other.GovernanceMemberId}/end", new EndGovernanceMemberRequest("x"))),
        new("GovernanceController.GrantAdministrator", "other company's user", Post, (own, other) =>
            ("/api/v1/governance/administrators", new GrantAdministratorRequest(other.UserId, "x"))),
        new("GovernanceController.RemoveAdministrator", "other company's user", Post, (own, other) =>
            ($"/api/v1/governance/administrators/{other.UserId}/remove", new RemoveAdministratorRequest(Guid.NewGuid(), "x"))),
        // Phase 7: role and assignment writes naming the other company's role / user / branch answer 404 or 400 (a foreign id is an unknown id).
        new("RolesController.Update", "other company's role", Put, (own, other) =>
            ($"/api/v1/roles/{other.RoleId}", new UpdateRoleRequest("Hijacked", null, []))),
        new("RolesController.Update", "other company's role (system)", Put, (own, other) =>
            ($"/api/v1/roles/{other.RoleId}", new UpdateRoleRequest("Administrator", null, ["Sales.View"], RoleScope.Company, null))),
        new("RolesController.Duplicate", "other company's role", Post, (own, other) =>
            ($"/api/v1/roles/{other.RoleId}/duplicate", null)),
        new("RolesController.SetActive", "other company's role", Post, (own, other) =>
            ($"/api/v1/roles/{other.RoleId}/status", new SetRoleActiveRequest(false))),
        new("RolesController.Create", "branch role at other company's branch", Post, (own, other) =>
            ("/api/v1/roles", new CreateRoleRequest("Cross branch", null, ["Sales.View"], RoleScope.Branch, other.BranchId))),
        new("RoleAssignmentsController.Assign", "other company's user", Post, (own, other) =>
            ($"/api/v1/users/{other.StaffUserId}/roles", new AssignRoleRequest(own.RoleId, "x"))),
        new("RoleAssignmentsController.Assign", "other company's role", Post, (own, other) =>
            ($"/api/v1/users/{own.StaffUserId}/roles", new AssignRoleRequest(other.RoleId, "x"))),
        new("RoleAssignmentsController.End", "other company's user and assignment", Post, (own, other) =>
            ($"/api/v1/users/{other.UserId}/roles/{other.AssignmentId}/end", new EndRoleAssignmentRequest("x"))),
        new("RoleAssignmentsController.End", "own user, other company's assignment", Post, (own, other) =>
            ($"/api/v1/users/{own.StaffUserId}/roles/{other.AssignmentId}/end", new EndRoleAssignmentRequest("x"))),
        new("ExchangeRatesController.Update", "other company's rate", Put, (own, other) =>
            ($"/api/v1/exchange-rates/{other.ExchangeRateId}", new UpsertExchangeRateRequest(own.CurrencyId, 5m, Today))),
    ];

    /// <summary>Actions with no company data: platform masters (units, currencies, permissions, roles), authentication, and the caller's own account.</summary>
    public static readonly HashSet<string> PlatformActions =
    [
        "UnitsController.List", "UnitsController.Get", "UnitsController.Create", "UnitsController.Update", "UnitsController.SetActive",
        "CurrenciesController.List", "CurrenciesController.Create", "CurrenciesController.Update", "CurrenciesController.SetActive",
        "PermissionsController.List",
        // Phase 7: units and currencies stay platform rows; their company writes are refused (403 reference_data_platform_managed) and the platform surface manages them.
        "PlatformReferenceDataController.Units", "PlatformReferenceDataController.CreateUnit", "PlatformReferenceDataController.UpdateUnit", "PlatformReferenceDataController.SetUnitActive",
        "PlatformReferenceDataController.Currencies", "PlatformReferenceDataController.CreateCurrency", "PlatformReferenceDataController.UpdateCurrency", "PlatformReferenceDataController.SetCurrencyActive",
        // Platform data reset (Platform:DataResetEnabled, off by default): platform admin only; a whole-database development reset with no
        // company scope by design (it empties every company, and returns table names and row counts only). Covered by PlatformDataResetApiTests.
        "PlatformDataResetController.Status", "PlatformDataResetController.Preview", "PlatformDataResetController.Reset",
        // country-state-masters (D1, D8): Countries/States are global platform rows like units and currencies (no CompanyId); company writes
        // follow the same reference-data guard and the platform console manages them.
        "CountriesController.List", "CountriesController.Get", "CountriesController.Lookup", "CountriesController.Create", "CountriesController.Update", "CountriesController.SetActive",
        "StatesController.List", "StatesController.Get", "StatesController.Lookup", "StatesController.Create", "StatesController.Update", "StatesController.SetActive",
        "PlatformGeographyController.Countries", "PlatformGeographyController.CountryLookup", "PlatformGeographyController.CreateCountry", "PlatformGeographyController.UpdateCountry", "PlatformGeographyController.SetCountryActive",
        "PlatformGeographyController.States", "PlatformGeographyController.StateLookup", "PlatformGeographyController.CreateState", "PlatformGeographyController.UpdateState", "PlatformGeographyController.SetStateActive",
        "UsersController.UpdateOwnUsername", "UsersController.ChangeOwnPassword",
        // Phase 6: the platform surface never reads company data (no company context: company-owned queries fail closed); the governance catalogue is global.
        "PlatformAuthController.Login", "PlatformCompaniesController.List", "PlatformCompaniesController.Currencies", "PlatformCompaniesController.Create",
        "PlatformCompaniesController.SetStatus", "GovernanceController.Permissions",
        // Global search GS-D12: platform-session routes addressing one company by id (no company data); covered by GlobalSearchApiTests.PlatformFeatureEndpoints_*.
        "PlatformCompaniesController.Features", "PlatformCompaniesController.SetFeature",
        // DB release automation: platform admin only (PlatformPolicies.Admin); reads the environment-wide ops journal, never company rows.
        "PlatformDbReleasesController.Overview", "PlatformDbReleasesController.Run", "PlatformDbReleasesController.Script", "PlatformDbReleasesController.Retry",
        // AI assist: platform admin only (PlatformPolicies.Admin); connections are platform rows (D14, AiProviderConnection has no company id, the service reads no company-owned table), no company data.
        "PlatformAiConnectionsController.Create", "PlatformAiConnectionsController.Get", "PlatformAiConnectionsController.List",
        "PlatformAiConnectionsController.Status", "PlatformAiConnectionsController.Test", "PlatformAiConnectionsController.Update",
        // Payment gateway: platform admin only (PlatformPolicies.Admin); the offered-gateway catalogue is a platform table and Companies lists per-company status counts for the platform console, no company rows.
        "PlatformPaymentGatewaysController.List", "PlatformPaymentGatewaysController.SetOffered", "PlatformPaymentGatewaysController.Companies",
        // Payment gateway webhook: anonymous by design (signature-verified); the company is taken from the stored connection named by the route connection id, never from the caller.
        "PaymentWebhooksController.Receive",
        "AuthController.Login", "AuthController.Refresh", "AuthController.SwitchCompany", "AuthController.Logout", "AuthController.Me",
        // Forgot-password step 1: anonymous like Login; it resolves the requester's single company and stamps the notification there
        // (PasswordResetRequestTests: shared accounts get nothing, the audience is that company only).
        "AuthController.ForgotPassword",
    ];

    /// <summary>Company-scoped actions exercised by other tests: users (AuthCompanyApiTests, L1), settings update and the create-only endpoints
    /// whose isolation is the stamping/uniqueness proven by <c>CompanyIsolationApiTests</c> (create under A leaves B unchanged).</summary>
    public static readonly HashSet<string> CoveredElsewhere =
    [
        // R4: the layout writes take no foreign id (user from the token, company from the request); isolation per user and company is proved by DashboardApiTests.
        "DashboardController.SaveLayout", "DashboardController.ResetLayout",
        // R3c: charge types and bulk runs carry no foreign id in their input; a run, adjustment or rule id of another company is a 404 through the company query filter (MarginToolsApiTests).
        "PurchaseChargeTypesController.Create", "PurchaseChargeTypesController.Update", "PurchaseCostAdjustmentsController.Get", "PricingBulkController.Lines", "PricingBulkController.Get",
        "UsersController.List", "UsersController.Get", "UsersController.Create", "UsersController.Update", "UsersController.SetStatus", "UsersController.ResetPassword",
        "SettingsController.Update", "BranchesController.Create", "SuppliersController.Create", "CustomersController.Create",
        // TP-1: TaxProfilesController.SeedStandard and TaxAssignmentsController.ClearRedundantOverrides only ever act on the caller's own company and country (no foreign id in their input);
        // the same-name and ownership rules are proven by Create_SameNameTaxProfileInBothCompanies_SucceedsButDuplicateWithinACompanyIsRefused and the writes above.
        "TaxProfilesController.SeedStandard", "TaxAssignmentsController.ClearRedundantOverrides",
        // print-documents P1: UploadLogo is multipart (this table sends JSON); the logo is stored for the caller's own company and a foreign/unknown branchId
        // is a 404 through the same BranchUsableAsync check as PutBranch/DeleteBranch above (PrintDocumentsApiTests covers the upload rules).
        "PrintSettingsController.UploadLogo",
        "ExpenseCategoriesController.Create", "FinancialAccountsController.Create", "ExchangeRatesController.Create",
        // Phase 07: reversing another company's transaction id is a 404 and writes nothing - CashBankOperationsApiTests.Reverse_AnotherCompanysTransaction_IsNotFound_AndUnknownIdIsNotFound.
        "FinancialTransactionsController.Reverse",
        // Notifications N1: every action reads through NotificationService.Visible (company query filter + per-user audience); a company-B row whose audience key
        // matches A's reader exactly is never listed, counted, read, targeted or pending - NotificationVisibilityPostgresTests.AnotherCompanysNotification_IsNeverListedReadOrTargeted_EvenWithAMatchingAudienceKey.
        "NotificationsController.List", "NotificationsController.Get", "NotificationsController.UnreadCount", "NotificationsController.PendingActions",
        "NotificationsController.Target", "NotificationsController.MarkRead", "NotificationsController.MarkSelectedRead", "NotificationsController.ReadAll",
        // Notifications N5: PushApiTests (own rows only: Delete of an unknown / foreign endpoint changes nothing) and PushSubscriptionServiceTests.Upsert_SameEndpointInAnotherCompany_IsALoneRow_PerCompany (company query filter on every read).
        "PushController.VapidPublicKey", "PushController.Upsert", "PushController.Delete",
        // Notifications N3: AnnouncementsApiTests.OtherCompanysAnnouncementAndIds_Are404Or400_AndNothingChanges (same IsolationWorld) - B gets 404 for A's announcement on get and recall,
        // never lists it, and A's branch / role ids in a preview or create are a 400; the other actions only ever act on the caller's own company (company query filter on every read).
        "AnnouncementsController.List", "AnnouncementsController.Get", "AnnouncementsController.Preview", "AnnouncementsController.Create", "AnnouncementsController.Recall",
        // Phase 5 access API: a user (or assignment) of another company answers 404 - UserAccessApiTests.Get_UnknownUserAndNonMemberAndForeignCompanyUser_AreNotFound_WithIdenticalBodies
        // (read, events and a write against a foreign-company user); assignments carry their own company id and composite FKs (AddUserBranchAssignmentsMigrationTests constraint test).
        "UserAccessController.Get", "UserAccessController.Events", "UserAccessController.SetScope", "UserAccessController.AddAssignment",
        "UserAccessController.EndAssignment", "UserAccessController.SetPrimary", "UserAccessController.Reassign", "UserAccessController.SetStatus",
        // Phase 9: stock transfers - StockTransferApiTests.OtherCompanysIds_Are404OrRefused_AndNothingChanges (list / detail of the other company, every write on its
        // transfer is a 404, create naming its locations / products / units is a 400 on the field, row counts unchanged) on the same two-company IsolationWorld.
        "StockTransfersController.List", "StockTransfersController.Get", "StockTransfersController.Create", "StockTransfersController.Update", "StockTransfersController.Submit",
        "StockTransfersController.Approve", "StockTransfersController.Reject", "StockTransfersController.Cancel", "StockTransfersController.Dispatch",
        "StockTransfersController.Receive", "StockTransfersController.Resolve",
        "StockTransfersController.RequesterApprove", "StockTransfersController.RequesterReject", // FI-D48: same test, both a 404 for the other company
        "StockTransfersController.SourceAvailability", // FI-D52: same test, the other company's location is a 400 on sourceLocationId
        // Functional improvements Phase 03: TransferRequestFulfilmentApiTests.OtherCompanysTransfer_IsA404ForCloseAndHistory_AndNeverInTheReadyQueue (same IsolationWorld).
        "StockTransfersController.Close", "StockTransfersController.History", "StockTransfersController.ReadyForShipment",
        // Functional improvements Phase 04: ShipmentsApiTests.OtherCompanysShipmentConsignmentAndReservation_Are404_ForReadsAndEveryWrite_AndNothingChanges (same IsolationWorld):
        // the other company's shipment / consignment / reservation is never listed, its detail is a 404 and every write on it (update, cancel, vehicles, allocations, assign, load,
        // release) is a 404; creates naming its source location / vehicle / request line are a 400 on the field.
        "ShipmentsController.List", "ShipmentsController.Get", "ShipmentsController.EligibleVehicles", "ShipmentsController.Create", "ShipmentsController.Update", "ShipmentsController.Cancel",
        "ShipmentsController.AddVehicle", "ShipmentsController.RemoveVehicle", "ShipmentsController.Allocate", "ShipmentsController.ChangeAllocation",
        "ShipmentsController.CancelAllocation", "ShipmentsController.AssignVehicle", "ShipmentsController.CancelConsignment", "ShipmentsController.Load",
        "ConsignmentsController.List", "ConsignmentsController.Get", "StockReservationsController.List", "StockReservationsController.Release",
        // Functional improvements Phase 05: ShipmentsApiTests.OtherCompanysShipmentConsignmentAndReservation_Are404_ForReadsAndEveryWrite_AndNothingChanges (same IsolationWorld) also covers the
        // shipment dispatch, the consignment receipts (record / post / list / get) and the transit views: the other company's ids are 404 and no transit row of it is ever listed;
        // ShipmentDispatchApiTests covers the in-company destination / source isolation of the same endpoints.
        "ShipmentsController.Dispatch", "ConsignmentsController.RecordReceipt", "ConsignmentsController.PostReceipt", "ConsignmentsController.ListReceipts",
        "ConsignmentsController.GetReceipt", "TransitController.List",
        // Functional improvements Phase 06: the same ShipmentsApiTests isolation test also covers receipt approve / reject and the dispositions (record / list): the other company's consignment is a 404.
        "ConsignmentsController.ApproveReceipt", "ConsignmentsController.RejectReceipt", "ConsignmentsController.RecordDisposition", "ConsignmentsController.ListDispositions",
        // FI-D53..D55 vehicle tracking: the same ShipmentsApiTests isolation test - arrive / expected arrival / leg update on A's ids are 404 from B, and B's trip board never shows A's vehicle or trip.
        "ConsignmentsController.Arrive", "ShipmentsController.SetExpectedArrival", "ShipmentsController.UpdateVehicle", "VehicleTripsController.List",
        // FI-D56: moving A's allocation line from B is a 404 in the same test.
        "ShipmentsController.MoveAllocation",
        // FI-D57: a return leg on A's consignment, A's crates out / back from B are 404 in the same test.
        "ShipmentsController.CreateReturnLeg", "ShipmentsController.SetCratesOut", "ConsignmentsController.SetCratesBack",
        // FI-D58: send-backs on A's consignment from B are 404 (create, list) and B's send-back list never shows A's; A's send-back id is 404 for get / receive / cancel.
        "ConsignmentsController.CreateSendBack", "ConsignmentsController.ListSendBacks",
        "SendBacksController.List", "SendBacksController.Get", "SendBacksController.Receive", "SendBacksController.Cancel",
        // Phase 08: category / subcategory masters - ProductCategoriesApiTests.OtherCompanysCategory_IsNeverListedAnd404OnUpdateAndStatus (never listed, 404 on every write)
        // and Product_WithAnotherCompanysCategoryOrSubcategory_Is400AndChangesNothing (product create/update naming a foreign category / subcategory is a 400).
        "ProductCategoriesController.List", "ProductCategoriesController.Create", "ProductCategoriesController.Update", "ProductCategoriesController.SetActive",
        "ProductCategoriesController.CreateSubcategory", "ProductCategoriesController.UpdateSubcategory", "ProductCategoriesController.SetSubcategoryActive",
        // AI assist: AiIsolationApiTests.AiSettingsCapabilitiesImproveAndAuditEvents_OfCompanyA_NeverReachCompanyB (same IsolationWorld) - A's switch, caps, usage counter and ai.* audit events
        // never show in, count against or change B's settings / capabilities / counter / governance events, and a cap reached in A does not refuse B.
        // Payment gateway: every gateway table (PaymentGatewayConnection, GatewayPayment, GatewayRefund, GatewayWebhookEvent, PaymentLink, PaymentReferenceClaim) carries the company query filter and
        // is asserted by CompanyQueryFilterTests (Sellora.Tests); every action below reads or writes only through those filtered sets or an invoice looked up through the filtered SalesInvoices
        // (another company's invoice / payment / refund id is a 404). No HTTP-level two-company case exists yet: the IsolationWorld companies do not have the PaymentGateway feature switched on.
        "PaymentGatewaySettingsController.Get", "PaymentGatewaySettingsController.Save", "PaymentGatewaySettingsController.Test", "PaymentGatewaySettingsController.Enable",
        "PaymentGatewaySettingsController.Disable", "PaymentGatewaySettingsController.CreateTestQr", "PaymentGatewaySettingsController.GetTestQr",
        "SalesController.GatewayAvailability", "SalesController.GatewayExcess", "SalesController.ApplyGatewayExcess", "SalesController.CreateGatewayQr",
        "SalesController.CreatePaymentLink", "SalesController.ListPaymentLinks", "SalesController.CancelPaymentLink", "SalesController.ListGatewayPayments",
        "SalesController.CreateGatewayRefund", "SalesController.ListGatewayRefunds", "SalesController.RetryGatewayRefund", "SalesController.RecordManualGatewayRefund",
        "AiController.Capabilities", "AiController.Improve", "AiSettingsController.Get", "AiSettingsController.Update",
    ];
}
