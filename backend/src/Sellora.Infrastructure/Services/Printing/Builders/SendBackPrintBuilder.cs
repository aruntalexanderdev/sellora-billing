using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Send-back print model: the Delivery Challan - Goods Return of damaged / rejected goods riding back to the shipment source (FI-D58). The sending branch (the consignment's
/// destination) is the consignor, the shipment source the consignee. Lines carry the quantity and the consignment line's unit; the bucket is part of the name. Value = base qty x
/// the consignment line's average dispatch cost (PD-D45). Number is "ConsignmentNo-SBn" (OP-008). Cancelled = CancelledAt. Visibility is the API's (<see cref="IPrintAccessCheck"/>).
/// </summary>
public sealed class SendBackPrintBuilder(SelloraDbContext db, IEffectivePermissionService permissions) : IPrintDocumentBuilder
{
    public const string Title = "Delivery Challan – Goods Return";

    public PrintDocumentType DocumentType => PrintDocumentType.SendBack;

    public static string NumberOf(string consignmentNo, int sequence) => $"{consignmentNo}-SB{sequence}";

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default)
    {
        var row = await (from b in db.ConsignmentSendBacks.AsNoTracking()
                         join c in db.Consignments.AsNoTracking() on b.ConsignmentId equals c.Id
                         where b.Id == documentId
                         select new { c.ConsignmentNo, b.Sequence, c.DestinationBranchId }).FirstOrDefaultAsync(ct);
        return row is null ? null : new PrintDocumentHead(row.DestinationBranchId, NumberOf(row.ConsignmentNo, row.Sequence), null, false);
    }

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var b = await db.ConsignmentSendBacks.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.Id == documentId, ct);
        var c = await db.Consignments.AsNoTracking().SingleAsync(x => x.Id == b.ConsignmentId, ct);
        var origin = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]).SingleAsync(x => x.Id == c.ShipmentId, ct);
        var returnShipment = await db.Shipments.AsNoTracking().IgnoreQueryFilters([BranchQueryFilter.Name]).Include(x => x.Vehicles).SingleAsync(x => x.Id == b.ReturnShipmentId, ct);
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, c.DestinationBranchId, [], ct);
        var decimals = ctx.BaseCurrency.DecimalPrecision;

        var lineIds = b.Lines.Select(l => l.ConsignmentLineId).Distinct().ToList();
        var consignmentLines = await db.ConsignmentLines.AsNoTracking().Where(l => lineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var transferLineIds = consignmentLines.Values.Select(l => l.StockTransferLineId).Distinct().ToList();
        var transferLines = await db.StockTransferLines.AsNoTracking().Where(l => transferLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var live = await PrintBuilderCommon.LoadProductFactsAsync(db, consignmentLines.Values.Select(l => l.ProductId), ct);

        var showValue = s.ChallanShowValue && await PrintBuilderCommon.CanSeeSourceCostAsync(db, permissions, origin.BranchId, "Shipments.View", ct);
        var costs = showValue ? await ChallanPrintSupport.DispatchCostsAsync(db, lineIds, ct) : [];

        var lines = new List<PrintLineDto>();
        foreach (var l in b.Lines.OrderBy(x => x.Bucket).ThenBy(x => x.Id))
        {
            var line = consignmentLines[l.ConsignmentLineId];
            transferLines.TryGetValue(line.StockTransferLineId, out var transferLine);
            var (name, hsn) = ChallanPrintSupport.LineFacts(transferLine, line.ProductId, live);
            var value = costs.TryGetValue(line.Id, out var cost) ? l.BaseQty * cost.PerBaseUnit : 0m;
            lines.Add(ChallanPrintSupport.Line(lines.Count + 1, $"{name} ({l.Bucket})", hsn, l.EnteredQty, line.UnitCode, value, showValue, decimals));
        }

        var locations = await ChallanPrintSupport.LocationsAsync(db, [origin.SourceLocationId, c.DestinationLocationId], ct);
        var consignee = locations[origin.SourceLocationId];
        var references = new List<PrintReferenceDto>
        {
            new("Consignment", c.ConsignmentNo, c.DispatchedAt is { } sent ? PrintBuilderCommon.IstDate(sent) : null),
            new("Return shipment", returnShipment.ShipmentNo, null),
        };
        var details = new List<PrintDetailDto> { new("Status", b.Status.ToString()) };
        details.AddRange(await ChallanPrintSupport.LegDetailsAsync(db, returnShipment.Vehicles, ct));
        details.AddRange(ChallanPrintSupport.TransportDetails(returnShipment));

        var meta = new PrintMetaDto(NumberOf(c.ConsignmentNo, b.Sequence), PrintBuilderCommon.IstDate(b.DispatchedAt ?? b.CreatedAt), ctx.BranchName, references,
            PrintBuilderCommon.LocationLabel(locations[c.DestinationLocationId]), PrintBuilderCommon.LocationLabel(consignee), null,
            await ChallanPrintSupport.UserNameAsync(db, b.CreatedByUserId, ct)) { Details = details };
        var party = await PrintBuilderCommon.BuildLocationPartyAsync(db, "Consignee", consignee, ct);

        return ChallanPrintSupport.Assemble(DocumentType, context, ctx, Title, b.CancelledAt != null, party, meta, lines, showValue, context.CopyLabels, s.ShowHsn);
    }
}
