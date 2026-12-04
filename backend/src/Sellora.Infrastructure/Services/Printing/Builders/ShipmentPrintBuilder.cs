using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Shipment print model: the Shipment Manifest (PD-D47). No party; source to destination (or "Multiple (n)"), the legs' vehicles, and the lines of every live consignment grouped
/// "ConsignmentNo → destination" followed by the send-backs riding on a return shipment. Values as for a consignment (dispatched shipment, ChallanShowValue, source-cost
/// visibility). A cancelled shipment (CancelledAt) prints with the watermark and lists the lines it still carries (a cancellation releases the quantity, so released lines are left out). A shipment without a source branch is for company-wide readers only.
/// </summary>
public sealed class ShipmentPrintBuilder(SelloraDbContext db, IEffectivePermissionService permissions) : IPrintDocumentBuilder
{
    public const string Title = "Shipment Manifest";

    public PrintDocumentType DocumentType => PrintDocumentType.Shipment;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default)
    {
        // The Shipment Branch filter: the source branch only; a company-level source (no branch) only for all-branch members.
        var row = await db.Shipments.AsNoTracking().Where(s => s.Id == documentId).Select(s => new { s.BranchId, s.ShipmentNo }).FirstOrDefaultAsync(ct);
        return row is null ? null : new PrintDocumentHead(row.BranchId, row.ShipmentNo, null, row.BranchId == null);
    }

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var shipment = await db.Shipments.AsNoTracking().AsSplitQuery().Include(x => x.Vehicles).Include(x => x.Consignments).ThenInclude(c => c.Lines).SingleAsync(x => x.Id == documentId, ct);
        var s = context.Settings;
        var cancelled = shipment.CancelledAt != null;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, shipment.BranchId, [], ct);
        var decimals = ctx.BaseCurrency.DecimalPrecision;

        var consignments = shipment.Consignments.Where(c => cancelled || c.Status != ConsignmentStatus.Cancelled).OrderBy(c => c.ConsignmentNo, StringComparer.Ordinal).ToList();
        var sendBacks = await db.ConsignmentSendBacks.AsNoTracking().Include(x => x.Lines).Where(x => x.ReturnShipmentId == shipment.Id && (cancelled || x.Status != SendBackStatus.Cancelled)).ToListAsync(ct);
        var sendBackLineIds = sendBacks.SelectMany(x => x.Lines).Select(l => l.ConsignmentLineId).Distinct().ToList();
        var sendBackConsignmentLines = await db.ConsignmentLines.AsNoTracking().Where(l => sendBackLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);

        var consignmentLines = consignments.SelectMany(c => c.Lines.Where(l => cancelled || l.Status == ConsignmentLineStatus.Active)).ToList();
        var allLines = consignmentLines.Concat(sendBackConsignmentLines.Values).ToList();
        var transferLineIds = allLines.Select(l => l.StockTransferLineId).Distinct().ToList();
        var transferLines = await db.StockTransferLines.AsNoTracking().Where(l => transferLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var live = await PrintBuilderCommon.LoadProductFactsAsync(db, allLines.Select(l => l.ProductId), ct);

        var dispatched = shipment.DispatchedAt != null;
        var showValue = dispatched && s.ChallanShowValue && await PrintBuilderCommon.CanSeeSourceCostAsync(db, permissions, shipment.BranchId, "Shipments.View", ct);

        var sendBackConsignmentIds = sendBackConsignmentLines.Values.Select(l => l.ConsignmentId).Distinct().ToList();
        var originConsignments = sendBackConsignmentIds.Count == 0 ? [] : await (
            from c in db.Consignments.AsNoTracking()
            join o in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on c.ShipmentId equals o.Id
            where sendBackConsignmentIds.Contains(c.Id)
            select new { c.Id, c.ConsignmentNo, o.SourceLocationId, OriginBranchId = o.BranchId }).ToDictionaryAsync(x => x.Id, ct);

        // FI-D28: send-back rows are valued at the ORIGINAL shipment's dispatch cost, so the reader must also see source cost at every origin branch;
        // otherwise the whole manifest prints without values (never a partial mix).
        foreach (var originBranch in originConsignments.Values.Select(o => o.OriginBranchId).Distinct())
        {
            if (!showValue) break;
            showValue = await PrintBuilderCommon.CanSeeSourceCostAsync(db, permissions, originBranch, "Shipments.View", ct);
        }
        var costs = showValue ? await ChallanPrintSupport.DispatchCostsAsync(db, allLines.Select(l => l.Id), ct) : [];

        var locationIds = new List<Guid> { shipment.SourceLocationId };
        locationIds.AddRange(consignments.Select(c => c.DestinationLocationId));
        locationIds.AddRange(originConsignments.Values.Select(o => o.SourceLocationId));
        var locations = await ChallanPrintSupport.LocationsAsync(db, locationIds, ct);

        var lines = new List<PrintLineDto>();
        foreach (var c in consignments)
        {
            var group = $"{c.ConsignmentNo} → {locations[c.DestinationLocationId].Name}";
            foreach (var l in c.Lines.Where(l => (cancelled || l.Status == ConsignmentLineStatus.Active) && l.EnteredQty > 0m).OrderBy(l => l.CreatedAt))
            {
                transferLines.TryGetValue(l.StockTransferLineId, out var transferLine);
                var (name, hsn) = ChallanPrintSupport.LineFacts(transferLine, l.ProductId, live);
                var value = costs.TryGetValue(l.Id, out var cost) ? cost.Value : 0m;
                lines.Add(ChallanPrintSupport.Line(lines.Count + 1, name, hsn, l.EnteredQty, l.UnitCode, value, showValue, decimals, group));
            }
        }
        foreach (var b in sendBacks.OrderBy(x => x.CreatedAt).ThenBy(x => x.Sequence))
        {
            foreach (var l in b.Lines.OrderBy(x => x.Bucket).ThenBy(x => x.Id))
            {
                var line = sendBackConsignmentLines[l.ConsignmentLineId];
                originConsignments.TryGetValue(line.ConsignmentId, out var origin);
                var group = origin is null ? "Send-back" : $"Send-back {SendBackPrintBuilder.NumberOf(origin.ConsignmentNo, b.Sequence)} → {locations[origin.SourceLocationId].Name}";
                transferLines.TryGetValue(line.StockTransferLineId, out var transferLine);
                var (name, hsn) = ChallanPrintSupport.LineFacts(transferLine, line.ProductId, live);
                var value = costs.TryGetValue(line.Id, out var cost) ? l.BaseQty * cost.PerBaseUnit : 0m;
                lines.Add(ChallanPrintSupport.Line(lines.Count + 1, $"{name} ({l.Bucket})", hsn, l.EnteredQty, line.UnitCode, value, showValue, decimals, group));
            }
        }

        var destinations = consignments.Select(c => c.DestinationLocationId).Distinct().ToList();
        var to = destinations.Count switch
        {
            0 => null,
            1 => PrintBuilderCommon.LocationLabel(locations[destinations[0]]),
            var n => $"Multiple ({n})",
        };

        var references = new List<PrintReferenceDto>();
        if (shipment.ReturnOfShipmentVehicleId is { } legId)
        {
            var outboundNo = await (from v in db.ShipmentVehicles.AsNoTracking()
                                    join o in db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]) on v.ShipmentId equals o.Id
                                    where v.Id == legId
                                    select o.ShipmentNo).FirstOrDefaultAsync(ct);
            if (outboundNo is not null) references.Add(new PrintReferenceDto("Return of", outboundNo, null));
        }

        var details = new List<PrintDetailDto> { new("Status", shipment.Status.ToString()) };
        if (!dispatched) details.Add(new PrintDetailDto("Dispatch", "Not yet dispatched"));
        if (shipment.PlannedDispatchDate is { } planned) details.Add(new PrintDetailDto("Planned dispatch", planned.ToString(ChallanPrintSupport.DateFormat)));
        details.AddRange(await ChallanPrintSupport.LegDetailsAsync(db, shipment.Vehicles, ct));
        details.AddRange(ChallanPrintSupport.TransportDetails(shipment));

        var date = shipment.DispatchedAt is { } sent ? PrintBuilderCommon.IstDate(sent) : shipment.PlannedDispatchDate ?? PrintBuilderCommon.IstDate(shipment.CreatedAt);
        var meta = new PrintMetaDto(shipment.ShipmentNo, date, ctx.BranchName, references, PrintBuilderCommon.LocationLabel(locations[shipment.SourceLocationId]), to, null,
            await ChallanPrintSupport.UserNameAsync(db, shipment.CreatedByUserId, ct)) { Details = details };

        return ChallanPrintSupport.Assemble(DocumentType, context, ctx, Title, cancelled, null, meta, lines, showValue, [], s.ShowHsn);
    }
}
