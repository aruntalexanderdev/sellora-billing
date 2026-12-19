namespace Sellora.Domain.Dashboard;

/// <summary>
/// R4: one dashboard widget. <see cref="PermissionCode"/> null = every signed-in user. <see cref="DefaultOrder"/> null = catalogue only (not in the system default layout).
/// <see cref="SupportsCompanyView"/> is false only for widgets that ignore the Company view toggle (pending actions).
/// </summary>
public sealed record DashboardWidgetDefinition(
    string Key, string Label, string? PermissionCode, IReadOnlyList<string> AllowedSizes, string DefaultSize, int? DefaultOrder, bool SupportsCompanyView = true);

/// <summary>The single source of truth for dashboard widgets: validation, the system default layout (O6, code-defined) and the layout GET all read it.</summary>
public static class DashboardWidgetCatalog
{
    /// <summary>Schema version of the stored layout document. A save with another value is rejected; it is not an optimistic lock.</summary>
    public const int CurrentVersion = 1;

    public static class Keys
    {
        public const string PendingActions = "pending-actions";
        public const string TodaySales = "today-sales";
        public const string TodayPurchases = "today-purchases";
        public const string StockValue = "stock-value";
        public const string CustomerDue = "customer-due";
        public const string LowStock = "low-stock";
        public const string RecentSales = "recent-sales";
        public const string RecentPurchases = "recent-purchases";
        public const string AboveMrpSales = "above-mrp-sales";
        public const string CostVariance = "cost-variance";
    }

    private static readonly string[] SM = ["S", "M"];
    private static readonly string[] ML = ["M", "L"];

    public static IReadOnlyList<DashboardWidgetDefinition> All { get; } =
    [
        new(Keys.PendingActions, "Pending actions", null, ML, "L", 1, SupportsCompanyView: false),
        new(Keys.TodaySales, "Today's sales", "Sales.View", SM, "S", 2),
        new(Keys.TodayPurchases, "Today's purchases", "Purchase.View", SM, "S", 3),
        new(Keys.StockValue, "Current stock value", "Inventory.View", SM, "S", 4),
        new(Keys.CustomerDue, "Outstanding customer due", "Sales.View", SM, "S", 5),
        new(Keys.LowStock, "Low stock items", "Inventory.View", ML, "L", 6),
        new(Keys.RecentSales, "Recent sales", "Sales.View", ML, "M", 7),
        new(Keys.RecentPurchases, "Recent purchases", "Purchase.View", ML, "M", 8),
        new(Keys.AboveMrpSales, "Above-MRP sales (today)", "Reports.Sales", SM, "S", null),
        new(Keys.CostVariance, "Cost variance (this month)", "Reports.Profit", SM, "S", null),
    ];

    private static readonly Dictionary<string, DashboardWidgetDefinition> ByKey = All.ToDictionary(w => w.Key, StringComparer.Ordinal);

    public static DashboardWidgetDefinition? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var d) ? d : null;

    /// <summary>The system default layout in order (8 widgets), before the permission filter.</summary>
    public static IReadOnlyList<DashboardWidgetDefinition> DefaultLayout { get; } =
        All.Where(w => w.DefaultOrder is not null).OrderBy(w => w.DefaultOrder).ToList();
}
