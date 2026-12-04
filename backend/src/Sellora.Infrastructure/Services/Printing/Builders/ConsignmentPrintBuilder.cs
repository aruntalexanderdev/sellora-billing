using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Consignment print model: the Delivery Challan of one destination of a shipment (PD-D47). Active lines at the entered quantity and unit as allocated, name and HSN from the
/// transfer line's snapshot. Value = Σ dispatch batch cost, only after dispatch (before it the challan says so) and only with ChallanShowValue for a reader who may see the
/// source's costs (PD-D45). A cancelled consignment, or one of a cancelled shipment, is not printable (404, like the read API). Visibility is the API's (<see cref="IPrintAccessCheck"/>).
/// </summary>
public sealed class ConsignmentPrintBuilder(SelloraDbContext db, IEffectivePermissionService permissions) : IPrintDocumentBuilder
{
    public const string Title = "Delivery Challan – Stock Transfer";

    public PrintDocumentType DocumentType => PrintDocumentType.Consignment;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default)
    {
        var row = await (from c in db.Consignments.AsNoTracking()
                         join s in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on c.ShipmentId equals s.Id
                         where c.Id == documentId && c.Status != ConsignmentStatus.Cancelled && s.Status != ShipmentStatus.Cancelled
                         select new { c.ConsignmentNo, s.BranchId }).FirstOrDefaultAsync(ct);
        return row is null ? null : new PrintDocumentHead(row.BranchId, row.ConsignmentNo, null, false);
    }

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var c = await db.Consignments.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.Id == documentId, ct);
        var shipment = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]).Include(x => x.Vehicles).SingleAsync(x => x.Id == c.ShipmentId, ct);
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, shipment.BranchId, [], ct);
        var decimals = ctx.BaseCurrency.DecimalPrecision;
        var active = c.Lines.Where(l => l.Status == ConsignmentLineStatus.Active).OrderBy(l => l.CreatedAt).ToList();

        var transferLineIds = active.Select(l => l.StockTransferLineId).Distinct().ToList();
        var transferLines = await db.StockTransferLines.AsNoTracking().Where(l => transferLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var live = await PrintBuilderCommon.LoadProductFactsAsync(db, active.Select(l => l.ProductId), ct);
        var transferIds = active.Select(l => l.StockTransferId).Distinct().ToList();
        var requestNos = await db.StockTransfers.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]).Where(t => transferIds.Contains(t.Id)).Select(t => t.TransferNo).ToListAsync(ct);

        var dispatched = c.DispatchedAt != null;
        var showValue = dispatched && s.ChallanShowValue && await PrintBuilderCommon.CanSeeSourceCostAsync(db, permissions, shipment.BranchId, "Shipments.View", ct);
        var costs = showValue ? await ChallanPrintSupport.DispatchCostsAsync(db, active.Select(l => l.Id), ct) : [];

        var lines = new List<PrintLineDto>();
        foreach (var l in active)
        {
            transferLines.TryGetValue(l.StockTransferLineId, out var transferLine);
            var (name, hsn) = ChallanPrintSupport.LineFacts(transferLine, l.ProductId, live);
            var value = costs.TryGetValue(l.Id, out var cost) ? cost.Value : 0m;
            lines.Add(ChallanPrintSupport.Line(lines.Count + 1, name, hsn, l.EnteredQty, l.UnitCode, value, showValue, decimals));
        }

        var locations = await ChallanPrintSupport.LocationsAsync(db, [shipment.SourceLocationId, c.DestinationLocationId], ct);
        var references = new List<PrintReferenceDto> { new("Shipment", shipment.ShipmentNo, null) };
        references.AddRange(requestNos.OrderBy(n => n, StringComparer.Ordinal).Select(n => new PrintReferenceDto("Transfer request", n, null)));

        var details = new List<PrintDetailDto>();
        if (!dispatched) details.Add(new PrintDetailDto("Dispatch", "Not yet dispatched"));
        var leg = shipment.Vehicles.Where(v => v.Id == c.ShipmentVehicleId).ToList();
        details.AddRange(await ChallanPrintSupport.LegDetailsAsync(db, leg, ct));
        details.AddRange(ChallanPrintSupport.TransportDetails(shipment));

        var destination = locations[c.DestinationLocationId];
        var meta = new PrintMetaDto(c.ConsignmentNo, PrintBuilderCommon.IstDate(c.DispatchedAt ?? c.CreatedAt), ctx.BranchName, references,
            PrintBuilderCommon.LocationLabel(locations[shipment.SourceLocationId]), PrintBuilderCommon.LocationLabel(destination), null,
            await ChallanPrintSupport.UserNameAsync(db, c.CreatedByUserId, ct)) { Details = details };
        var party = await PrintBuilderCommon.BuildLocationPartyAsync(db, "Consignee", destination, ct);

        return ChallanPrintSupport.Assemble(DocumentType, context, ctx, Title, false, party, meta, lines, showValue, context.CopyLabels, s.ShowHsn);
    }
}
