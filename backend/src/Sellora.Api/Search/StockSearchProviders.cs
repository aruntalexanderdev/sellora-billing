using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>Stock transfers by transfer number (BR14). Visibility: the automatic branch filter (creating branch, source or destination branch), as StockTransfersController.List.</summary>
public sealed class TransferSearchProvider(SelloraDbContext db) : ISearchProvider
{
    public string Type => SearchTypes.Transfers;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["StockTransfers.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct) =>
        SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.StockTransfers.AsNoTracking()
                .Where(t => EF.Functions.ILike(t.TransferNo, pattern, SearchQuery.EscapeChar) && !exclude.Contains(t.Id))
                .OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
                .Take(take)
                .Select(t => new { t.Id, t.TransferNo, t.Status, t.CreatedAt, t.SourceLocationId, t.DestinationLocationId, t.SourceBranchId, t.DestinationBranchId })
                .ToListAsync(token);
            if (rows.Count == 0) return [];

            var branches = await BranchLabels.LoadAsync(db, token);
            var locations = await StockLocationLabels.LoadAsync(db, token);
            string End(Guid? branchId, Guid locationId) => branches.Name(branchId) ?? locations.Name(locationId) ?? "?";
            return rows.Select(r => new SearchItemDto(r.Id, r.TransferNo,
                End(r.SourceBranchId, r.SourceLocationId) + " → " + End(r.DestinationBranchId, r.DestinationLocationId),
                r.Status.ToString(), DateOnly.FromDateTime(r.CreatedAt.UtcDateTime), null)).ToList();
        }, ct);
}

/// <summary>Shipments by shipment number (BR14), visible sources as ShipmentsController.List (<see cref="StockVisibility.ShipmentSourceIds"/>: a company-level source needs the company-level permission).</summary>
public sealed class ShipmentSearchProvider(SelloraDbContext db, IEffectivePermissionService effectivePermissions) : ISearchProvider
{
    public string Type => SearchTypes.Shipments;
    public IReadOnlyList<string> RequiredPermissions { get; } = ["Shipments.View"];
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public async Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var visibility = await StockVisibility.LoadAsync(db, effectivePermissions, "Shipments.View", ct);
        var sources = visibility.ShipmentSourceIds();
        if (sources.Count == 0) return SearchGroup.Empty;

        return await SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await db.Shipments.AsNoTracking()
                .Where(s => sources.Contains(s.SourceLocationId) && EF.Functions.ILike(s.ShipmentNo, pattern, SearchQuery.EscapeChar) && !exclude.Contains(s.Id))
                .OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id)
                .Take(take)
                .Select(s => new { s.Id, s.ShipmentNo, s.Status, s.SourceLocationId, s.PlannedDispatchDate })
                .ToListAsync(token);
            if (rows.Count == 0) return [];

            var ids = rows.Select(r => r.Id).ToList();
            var destinations = await db.Consignments.AsNoTracking()
                .Where(c => ids.Contains(c.ShipmentId) && c.Status != ConsignmentStatus.Cancelled)
                .Select(c => new { c.ShipmentId, c.DestinationLocationId })
                .ToListAsync(token);
            var locations = await StockLocationLabels.LoadAsync(db, token);
            return rows.Select(r =>
            {
                var to = destinations.Where(d => d.ShipmentId == r.Id).Select(d => locations.Name(d.DestinationLocationId) ?? "?").Distinct().ToList();
                var route = (locations.Name(r.SourceLocationId) ?? "?")
                    + (to.Count == 0 ? "" : " → " + string.Join(", ", to.Take(2)) + (to.Count > 2 ? $" +{to.Count - 2}" : ""));
                return new SearchItemDto(r.Id, r.ShipmentNo, route, r.Status.ToString(), r.PlannedDispatchDate, null);
            }).ToList();
        }, ct);
    }
}

/// <summary>
/// Consignments by consignment number (BR14, BR2): outgoing ones by source visibility (Shipments.View) and incoming ones by destination visibility
/// (Shipments.View, StockTransfers.Receive or StockTransfers.View), the same visibility ConsignmentsController.List builds. Cancelled consignments
/// and consignments of cancelled shipments are excluded (their detail is 404, as in the list).
/// </summary>
public sealed class ConsignmentSearchProvider(SelloraDbContext db, IEffectivePermissionService effectivePermissions) : ISearchProvider
{
    public string Type => SearchTypes.Consignments;
    public IReadOnlyList<string> RequiredPermissions { get; } = ConsignmentAccess.IncomingCodes;
    public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

    public async Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
    {
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var outgoing = set.PermittedBranches("Shipments.View") is { Count: 0 }
            ? null
            : await StockVisibility.LoadAsync(db, effectivePermissions, "Shipments.View", ct);
        var sources = outgoing?.ShipmentSourceIds() ?? [];
        var incoming = await StockVisibility.LoadAnyAsync(db, effectivePermissions, ConsignmentAccess.IncomingCodes, ct);
        var destinations = incoming?.Ids.ToList() ?? [];
        if (sources.Count == 0 && destinations.Count == 0) return SearchGroup.Empty;

        return await SearchTiers.CollectAsync(query, 1, async (pattern, exclude, take, token) =>
        {
            var rows = await (from c in db.Consignments.AsNoTracking()
                              join s in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on c.ShipmentId equals s.Id
                              where c.Status != ConsignmentStatus.Cancelled && s.Status != ShipmentStatus.Cancelled
                                  && (sources.Contains(s.SourceLocationId) || destinations.Contains(c.DestinationLocationId))
                                  && EF.Functions.ILike(c.ConsignmentNo, pattern, SearchQuery.EscapeChar) && !exclude.Contains(c.Id)
                              orderby c.CreatedAt descending, c.Id
                              select new { c.Id, c.ConsignmentNo, c.Status, c.DestinationLocationId, s.SourceLocationId, s.PlannedDispatchDate })
                .Take(take).ToListAsync(token);
            if (rows.Count == 0) return [];

            var locations = await StockLocationLabels.LoadAsync(db, token);
            return rows.Select(r => new SearchItemDto(r.Id, r.ConsignmentNo,
                (locations.Name(r.SourceLocationId) ?? "?") + " → " + (locations.Name(r.DestinationLocationId) ?? "?"),
                r.Status.ToString(), r.PlannedDispatchDate, null)).ToList();
        }, ct);
    }
}
