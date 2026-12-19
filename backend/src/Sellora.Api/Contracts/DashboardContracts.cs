using Sellora.Domain.Entities;
using Sellora.Domain.Stock;

namespace Sellora.Api.Contracts;

public record DashboardSalesSummaryDto(decimal Amount, int TransactionCount);

public record DashboardPurchaseSummaryDto(decimal Amount, int TransactionCount);

public record DashboardLowStockItemDto(
    Guid ProductId, string Name, string BaseUnitLabel, decimal QuantityOnHand, decimal ReorderLevel, StockStatus Status,
    int BaseDecimalPlaces = 0,
    // ---- R3b: the branch the row is for (set in the Company view, one row per product per branch); null = the product level / single-branch view.
    Guid? BranchId = null, string? BranchName = null
);

public record DashboardRecentSaleDto(Guid Id, string InvoiceNo, string CustomerName, decimal GrandTotal, SalesStatus Status, DateTimeOffset CreatedAt);

public record DashboardRecentPurchaseDto(Guid Id, string PurchaseNo, string SupplierName, decimal GrandTotal, PurchaseStatus Status, DateTimeOffset CreatedAt);

/// <summary>
/// Every section is nullable and independently populated based on the caller's own permissions
/// (docx §7/§14 — Dashboard is open to all authenticated users, but a Sales-only user shouldn't see
/// purchase figures any more than the Purchases screen would show them). This is enforced here, not
/// just hidden in the UI, per the app-wide rule that frontend checks never replace backend authorization.
/// </summary>
public record DashboardDto(
    DashboardSalesSummaryDto? TodaysSales,
    DashboardPurchaseSummaryDto? TodaysPurchases,
    decimal? CurrentStockValue,
    decimal? OutstandingCustomerDue,
    IReadOnlyList<DashboardLowStockItemDto>? LowStockItems,
    IReadOnlyList<DashboardRecentSaleDto>? RecentSales,
    IReadOnlyList<DashboardRecentPurchaseDto>? RecentPurchases
);

// ---- R4: customisable dashboard ----------------------------------------------------------------------------------------------------

public record DashboardAmountDto(decimal Amount);

public record DashboardAboveMrpSummaryDto(int LineCount, int InvoiceCount, decimal ExcessAmount);

public record DashboardCostVarianceSummaryDto(decimal Amount, int Count, DateOnly From, DateOnly To);

/// <summary><c>Settings</c> is reserved (R4-OQ6): null or <c>{}</c>.</summary>
public record DashboardWidgetPlacementDto(string Key, string Size, System.Text.Json.JsonElement? Settings = null);

public record DashboardWidgetDefinitionDto(string Key, string Label, IReadOnlyList<string> AllowedSizes, string DefaultSize, bool SupportsCompanyView);

public record DashboardLayoutDto(bool IsDefault, int Version, IReadOnlyList<DashboardWidgetPlacementDto> Widgets, IReadOnlyList<DashboardWidgetDefinitionDto> Catalogue);

public record SaveDashboardLayoutRequest(int Version, IReadOnlyList<DashboardWidgetPlacementDto>? Widgets);
