using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Stock transfer print model (PD-D47). A legacy direct-dispatched transfer is a Delivery Challan: dispatched quantity in the unit it was dispatched in, value = Σ dispatch
/// batch cost. Any other transfer is a "Stock Transfer Request": approved (else requested) quantity in the requested unit, no value, no copy labels. Shipment-flow dispatch
/// keeps its line snapshot in base units (FI-D38a), which is never printed; those challans are the consignment prints. Name and HSN are the line's snapshot (PD-D27).
/// </summary>
public sealed class StockTransferPrintBuilder(SelloraDbContext db, IEffectivePermissionService permissions) : IPrintDocumentBuilder
{
    public const string ChallanTitle = "Delivery Challan – Stock Transfer";
    public const string RequestTitle = "Stock Transfer Request";

    public PrintDocumentType DocumentType => PrintDocumentType.StockTransfer;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default)
    {
        // The entity's own Branch filter: creating branch or either endpoint's branch.
        var row = await db.StockTransfers.AsNoTracking().Where(t => t.Id == documentId)
            .Select(t => new { t.BranchId, t.TransferNo, t.SourceBranchId, t.DestinationBranchId }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var access = new[] { (Guid?)row.BranchId, row.SourceBranchId, row.DestinationBranchId }.Where(b => b != null).Select(b => b!.Value).Distinct().ToList();
        return new PrintDocumentHead(row.BranchId, row.TransferNo, access, false);
    }

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var t = await db.StockTransfers.AsNoTracking().AsSplitQuery().Include(x => x.Lines).ThenInclude(l => l.Batches).SingleAsync(x => x.Id == documentId, ct);
        var s = context.Settings;
        var legacy = t.DispatchedAt != null; // only the removed direct dispatch stamps the request itself (shipment dispatch stamps the shipment)
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, t.SourceBranchId, [], ct); // the consignor: the source's branch, the company for a company-level source
        var locations = await ChallanPrintSupport.LocationsAsync(db, [t.SourceLocationId, t.DestinationLocationId], ct);
        var live = await PrintBuilderCommon.LoadProductFactsAsync(db, t.Lines.Where(l => l.ProductName == null).Select(l => l.ProductId), ct);
        var decimals = ctx.BaseCurrency.DecimalPrecision;

        var showValue = legacy && s.ChallanShowValue && await PrintBuilderCommon.CanSeeSourceCostAsync(db, permissions, t.SourceBranchId, "StockTransfers.View", ct);

        var lines = new List<PrintLineDto>();
        foreach (var l in t.Lines.OrderBy(x => x.LineNo))
        {
            var (qty, unit) = legacy ? (l.DispatchedQty ?? 0m, l.DispatchUnitCode ?? l.UnitCode) : (l.ApprovedQty ?? l.RequestedQty, l.UnitCode);
            if (qty <= 0) continue;
            var (name, hsn) = ChallanPrintSupport.LineFacts(l, l.ProductId, live);
            var value = legacy ? l.Batches.Where(b => b.ConsignmentLineId == null).Sum(b => b.DispatchedBaseQty * b.UnitCost) : 0m;
            lines.Add(ChallanPrintSupport.Line(lines.Count + 1, name, hsn, qty, unit, value, showValue, decimals));
        }

        var details = new List<PrintDetailDto>();
        if (!legacy) details.Add(new PrintDetailDto("Status", t.Status.ToString()));
        if (PrintBuilderCommon.Clean(t.Notes) is { } notes) details.Add(new PrintDetailDto("Notes", notes));

        var source = locations[t.SourceLocationId];
        var destination = locations[t.DestinationLocationId];
        var date = PrintBuilderCommon.IstDate(t.DispatchedAt ?? t.CreatedAt);
        var meta = new PrintMetaDto(t.TransferNo, date, ctx.BranchName, [], PrintBuilderCommon.LocationLabel(source), PrintBuilderCommon.LocationLabel(destination), null,
            await ChallanPrintSupport.UserNameAsync(db, t.CreatedByUserId, ct)) { Details = details };
        var party = await PrintBuilderCommon.BuildLocationPartyAsync(db, "Consignee", destination, ct);

        return ChallanPrintSupport.Assemble(DocumentType, context, ctx, legacy ? ChallanTitle : RequestTitle, t.Status == StockTransferStatus.Cancelled, party, meta, lines, showValue,
            legacy ? context.CopyLabels : [], s.ShowHsn);
    }
}
