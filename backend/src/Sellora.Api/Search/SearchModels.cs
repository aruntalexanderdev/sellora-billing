using Sellora.Api.Contracts;

namespace Sellora.Api.Search;

/// <summary>The searchable types of the contract, in response order.</summary>
public static class SearchTypes
{
    public const string Invoices = "invoices";
    public const string SalesReturns = "sales-returns";
    public const string Purchases = "purchases";
    public const string PurchaseReturns = "purchase-returns";
    public const string Transfers = "transfers";
    public const string Shipments = "shipments";
    public const string Consignments = "consignments";
    public const string Expenses = "expenses";
    public const string Customers = "customers";
    public const string Suppliers = "suppliers";
    public const string Products = "products";
    public const string Categories = "categories";

    public static readonly IReadOnlyList<string> All =
        [Invoices, SalesReturns, Purchases, PurchaseReturns, Transfers, Shipments, Consignments, Expenses, Customers, Suppliers, Products, Categories];
}

/// <summary>Whether a type's rows belong to branches (the controller checks the permission at the active branch) or are company-wide (BR3).</summary>
public enum SearchPermissionScope { BranchScoped, CompanyWide }

/// <summary>What the controller established for the request: scope and what the caller may see in a row. Providers rely on the automatic company/branch query filters.</summary>
/// <param name="CompanyView">True for <c>?scope=company</c> (the branch context was widened).</param>
/// <param name="ActiveBranchId">The active branch (informational: the branch filter already applies it).</param>
/// <param name="CanSeeCustomerNames">Customers.View is held (GS-D11): customer names may appear on invoice rows.</param>
public sealed record SearchScope(bool CompanyView, Guid? ActiveBranchId, bool CanSeeCustomerNames);

/// <summary>A provider's answer: up to 5 rows, <paramref name="HasMore"/> when a 6th exists. <paramref name="BarcodeProductId"/> is set only by the product provider.</summary>
public sealed record SearchGroup(IReadOnlyList<SearchItemDto> Items, bool HasMore, Guid? BarcodeProductId = null)
{
    public static SearchGroup Empty { get; } = new([], false);
}

/// <summary>
/// One searchable type (GS-D19). The controller invokes a provider only when the caller holds one of <see cref="RequiredPermissions"/> (BR2, hard wall);
/// the provider itself applies tiered matching, relying on the automatic company and branch query filters (plus the module's explicit
/// visibility rules for shipments and consignments).
/// </summary>
public interface ISearchProvider
{
    string Type { get; }

    /// <summary>Any one of these grants the type (a single code for every type except consignments: Shipments.View, or StockTransfers.View / Receive for incoming).</summary>
    IReadOnlyList<string> RequiredPermissions { get; }

    SearchPermissionScope PermissionScope { get; }

    Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct);
}
