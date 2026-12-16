using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Inventory;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>
/// Phase 8 (D6): which stock locations a read may see, as an explicit predicate (NOT a global query filter: posting code must never be
/// narrowed). Visible = locations of branches in the READ scope (Phase 01: the active branch, or the allowed company scope under ?scope=company; <see cref="IBranchContext.ReadBranchIds"/>), further narrowed to the branches where the
/// required permission is held (<see cref="EffectivePermissionSet.PermittedBranches"/>), plus company-level locations (BranchId NULL and not a vehicle assigned to a branch; Phase 3/7
/// decision). Inactive locations stay visible for history. Also serves as the id → code/name/type lookup (location FKs are navigation-less).
/// </summary>
internal sealed class StockVisibility
{
    private readonly Dictionary<Guid, StockLocationLabel> _visible;

    private readonly HashSet<Guid> _companyLevel;
    private readonly bool _holdsCompanyLevel;
    private readonly Dictionary<Guid, Guid?> _owner;
    private readonly HashSet<Guid> _notInDefaultScope;

    private StockVisibility(Dictionary<Guid, StockLocationLabel> visible, HashSet<Guid> companyLevel, bool holdsCompanyLevel,
        Dictionary<Guid, Guid?>? owner = null, HashSet<Guid>? notInDefaultScope = null)
    {
        _visible = visible;
        _companyLevel = companyLevel;
        _holdsCompanyLevel = holdsCompanyLevel;
        _owner = owner ?? [];
        _notInDefaultScope = notInDefaultScope ?? [];
    }

    /// <summary>The branch that owns a visible location (its BranchId, or a vehicle's assigned branch); null = company-level or unknown.</summary>
    public Guid? OwnerBranchId(Guid locationId) => _owner.GetValueOrDefault(locationId);

    /// <summary>FI-D32 amendment: a company-level source (no owning branch) is visible to shipment readers only when they hold the permission
    /// company-wide (no branch narrowing) with an all-branch membership. Ordinary stock reads are unaffected.</summary>
    public bool IsShipmentSourceVisible(Guid locationId) => IsVisible(locationId) && (_holdsCompanyLevel || !_companyLevel.Contains(locationId));

    /// <summary>Ids of the locations whose shipments may be read (see <see cref="IsShipmentSourceVisible"/>).</summary>
    public List<Guid> ShipmentSourceIds() => _visible.Keys.Where(IsShipmentSourceVisible).ToList();

    /// <summary>Ids of the visible locations a read without an explicit location covers (never null; empty = nothing visible). For a balance
    /// read outside the Company view this leaves out the company-level locations an all-branch reader may still ask for explicitly.</summary>
    public IReadOnlyList<Guid> Ids => _visible.Keys.Where(id => !_notInDefaultScope.Contains(id)).ToList();

    public bool IsVisible(Guid locationId) => _visible.ContainsKey(locationId);

    public string? Code(Guid id) => _visible.TryGetValue(id, out var l) ? l.Code : null;
    public string? Name(Guid id) => _visible.TryGetValue(id, out var l) ? l.Name : null;
    public string? Type(Guid id) => _visible.TryGetValue(id, out var l) ? l.Type : null;

    /// <summary>
    /// <paramref name="permissionCode"/> null = branch access only (POS catalog: the cashier holds Sales.*, not Inventory.*).
    /// </summary>
    public static Task<StockVisibility> LoadAsync(
        SelloraDbContext db, IEffectivePermissionService effectivePermissions, string? permissionCode, CancellationToken ct) =>
        LoadCoreAsync(db, effectivePermissions, permissionCode, balances: false, ct);

    /// <summary>
    /// R1 (D1, owner decision 2026-12-15): visibility for stock BALANCE reads (quantities, values, average cost: stock overview and detail,
    /// stock reports, dashboard, pricing). As <see cref="LoadAsync"/>, but company-level locations (central warehouses, unassigned vehicles)
    /// are never part of a branch-limited reader's balances, and never part of a default (active-branch) figure: they are summed only in the
    /// Company view of a reader holding the permission company-level with an all-branch membership, who may also ask for one explicitly
    /// (location filter, stock detail). A branch user's figures are their branch's own locations only. Document visibility (transfers,
    /// purchases, shipments) keeps using <see cref="LoadAsync"/>, so a branch still sees a transfer coming from the central warehouse.
    /// </summary>
    public static Task<StockVisibility> LoadForBalancesAsync(
        SelloraDbContext db, IEffectivePermissionService effectivePermissions, string permissionCode, CancellationToken ct) =>
        LoadCoreAsync(db, effectivePermissions, permissionCode, balances: true, ct);

    private static async Task<StockVisibility> LoadCoreAsync(
        SelloraDbContext db, IEffectivePermissionService effectivePermissions, string? permissionCode, bool balances, CancellationToken ct)
    {
        IReadOnlySet<Guid>? permitted = null;
        if (permissionCode is not null)
        {
            var set = await effectivePermissions.GetCurrentAsync(ct);
            permitted = set.PermittedBranches(permissionCode);
        }

        var companyId = db.CompanyContext.RequireCompanyId();
        var rows = await db.StockLocations.AsNoTracking()
            .Where(l => l.CompanyId == companyId)
            .Select(l => new { l.Id, l.Code, l.Name, l.BranchId, l.LocationType })
            .ToListAsync(ct);

        // A vehicle's location row is company-level (BranchId NULL); its owner is the branch it is assigned to (D3). Only central
        // (unassigned) vehicles and company warehouses are company-level for visibility.
        var vehicleOwner = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId && v.AssignedBranchId != null)
            .Select(v => new { v.StockLocationId, v.AssignedBranchId })
            .ToDictionaryAsync(v => v.StockLocationId, v => v.AssignedBranchId, ct);

        // Phase 9 (D7): the company Transit location holds goods in flight between branches. It is visible only to a company-level
        // reader of the permission; branch-scoped readers (and the permission-less POS catalog) never get it in their sums and see the
        // in-transit quantity on the transfer document instead.
        // Company-wide membership as well: an AssignedBranches member with a company-scope role must not see other branches' goods in flight.
        // Phase 01 (FI-D11): additionally only in the explicit company view (?scope=company); the default active-branch read never shows goods in flight.
        var companyLevel = permissionCode is not null && permitted is null && db.BranchContext.AllowedBranchIds is null && db.BranchContext.IsCompanyScope;
        var holdsCompanyLevel = permissionCode is not null && permitted is null && db.BranchContext.AllowedBranchIds is null;

        var visible = rows
            .Where(l => companyLevel || l.LocationType != StockLocationType.Transit)
            .Select(l => new { l.Id, l.Code, l.Name, l.LocationType, Owner = l.BranchId ?? vehicleOwner.GetValueOrDefault(l.Id) })
            .Where(l => l.Owner is not { } b || (db.BranchContext.CanRead(b) && (permitted is null || permitted.Contains(b))))
            .Where(l => !balances || holdsCompanyLevel || l.Owner is not null)
            .ToDictionary(l => l.Id, l => new StockLocationLabel(l.Code, l.Name, l.LocationType.ToString()));
        var companyLevelIds = rows.Select(l => new { l.Id, Owner = l.BranchId ?? vehicleOwner.GetValueOrDefault(l.Id) })
            .Where(l => l.Owner is null && visible.ContainsKey(l.Id)).Select(l => l.Id).ToHashSet();
        var owner = rows.Where(l => visible.ContainsKey(l.Id))
            .ToDictionary(l => l.Id, l => l.BranchId ?? vehicleOwner.GetValueOrDefault(l.Id));
        var notInDefaultScope = balances && !db.BranchContext.IsCompanyScope ? companyLevelIds : null;
        return new StockVisibility(visible, companyLevelIds, holdsCompanyLevel, owner, notInDefaultScope);
    }

    /// <summary>
    /// R1 (D2): how a balance read splits its scope. Outside the Company view, or for one explicit location: a single ungrouped group (the
    /// classic per-product figure). In the Company view: one group per owning branch (ordered by branch code), one "Company" group for the
    /// visible company-level locations, and a "Total" group only for all-branch members, so a branch-assigned user never gets a
    /// combined figure across branches.
    /// </summary>
    public List<StockScopeGroup> Groups(SelloraDbContext db, BranchLabels labels, Guid? stockLocationId)
    {
        var scope = Scope(stockLocationId);
        if (stockLocationId is not null || !db.BranchContext.IsCompanyScope) return [new StockScopeGroup(null, null, null, StockScopeGroupKind.Ungrouped, scope)];

        var groups = scope.GroupBy(OwnerBranchId)
            .Select(g => g.Key is { } b
                ? new StockScopeGroup(b, labels.Code(b), labels.Name(b), StockScopeGroupKind.Branch, g.ToList())
                : new StockScopeGroup(null, null, "Company locations", StockScopeGroupKind.Company, g.ToList()))
            .OrderBy(g => g.Kind).ThenBy(g => g.BranchCode, StringComparer.Ordinal)
            .ToList();
        if (groups.Count == 0) return [new StockScopeGroup(null, null, null, StockScopeGroupKind.Ungrouped, scope)];
        if (db.BranchContext.AllowedBranchIds is null && groups.Count > 1)
            groups.Add(new StockScopeGroup(null, null, "All branches", StockScopeGroupKind.Total, scope));
        return groups;
    }

    /// <summary>The union of the visibilities of every code the caller holds somewhere (FI-D32: incoming consignments); null when none is held.</summary>
    public static async Task<StockVisibility?> LoadAnyAsync(
        SelloraDbContext db, IEffectivePermissionService effectivePermissions, IEnumerable<string> codes, CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var visible = new Dictionary<Guid, StockLocationLabel>();
        var companyLevel = new HashSet<Guid>();
        var holds = false;
        var any = false;
        foreach (var code in codes)
        {
            var permitted = set.PermittedBranches(code);
            if (permitted is not null && permitted.Count == 0) continue;
            any = true;
            var one = await LoadAsync(db, effectivePermissions, code, ct);
            foreach (var (id, label) in one._visible) visible.TryAdd(id, label);
            companyLevel.UnionWith(one._companyLevel);
            holds |= one._holdsCompanyLevel;
        }
        return any ? new StockVisibility(visible, companyLevel, holds) : null;
    }

    /// <summary>403 <c>branch_access_denied</c> for an explicit location filter that is unknown, foreign or not visible (one answer, no existence leak).</summary>
    public ObjectResult? DenyUnlessVisible(ControllerBase controller, Guid? stockLocationId)
    {
        if (stockLocationId is not { } id || IsVisible(id)) return null;
        return controller.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "You do not have access to this stock location.",
            extensions: new Dictionary<string, object?> { ["code"] = CompanyContextMiddleware.BranchAccessDeniedCode });
    }

    /// <summary>Visible locations, or exactly the one requested (already checked by <see cref="DenyUnlessVisible"/>).</summary>
    public List<Guid> Scope(Guid? stockLocationId) => stockLocationId is { } id ? [id] : Ids.ToList();

    /// <summary>Per-product, per-location balances (existing rows only) of the given products inside <paramref name="scope"/>.</summary>
    public async Task<Dictionary<Guid, List<StockLocationBalanceDto>>> BalancesAsync(
        SelloraDbContext db, IReadOnlyCollection<Guid> productIds, List<Guid> scope, CancellationToken ct)
    {
        var rows = await db.StockItems.AsNoTracking()
            .Where(s => productIds.Contains(s.ProductId) && scope.Contains(s.StockLocationId))
            .Select(s => new { s.ProductId, s.StockLocationId, s.QuantityOnHand, s.AverageCost, s.ReservedQuantity })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.ProductId)
            .ToDictionary(g => g.Key, g => g
                .Select(r => new StockLocationBalanceDto(
                    r.StockLocationId, Code(r.StockLocationId) ?? "", Name(r.StockLocationId) ?? "", Type(r.StockLocationId) ?? "",
                    r.QuantityOnHand, r.AverageCost, r.QuantityOnHand * r.AverageCost,
                    r.ReservedQuantity, r.QuantityOnHand - r.ReservedQuantity))
                .OrderBy(b => b.Code, StringComparer.Ordinal)
                .ToList());
    }

    /// <summary>Company weighted average cost of a set of per-location rows: Σ(qty × avg) / Σ qty; with nothing on hand, the highest stored average (display only).</summary>
    public static decimal WeightedAverage(decimal qty, decimal value, decimal fallbackAverage) => qty > 0 ? value / qty : fallbackAverage;

    private sealed record StockLocationLabel(string Code, string Name, string Type);
}

/// <summary>Kind of a <see cref="StockScopeGroup"/>; the order is the row order inside one product.</summary>
internal enum StockScopeGroupKind { Ungrouped, Branch, Company, Total }

/// <summary>One slice of a balance read's scope (R1, D2): a branch's locations, the company-level locations, or the all-branch total.</summary>
internal sealed record StockScopeGroup(Guid? BranchId, string? BranchCode, string? BranchName, StockScopeGroupKind Kind, List<Guid> LocationIds);
