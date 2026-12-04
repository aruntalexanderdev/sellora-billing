using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Stock adjustment print model: a "Stock Adjustment Note". Quantity and unit as entered; product name is the adjustment's own snapshot (PD-D27), the live name only on rows
/// not yet backfilled. The value is always shown (PD-D12): an increase is its entered unit cost x quantity, a decrease the Σ of what each ledger row drew from its batch x that
/// batch's cost (a decrease can span several batches). Base currency. No party, no HSN, no copy labels; never cancelled.
/// </summary>
public sealed class StockAdjustmentPrintBuilder(SelloraDbContext db) : IPrintDocumentBuilder
{
    public const string Title = "Stock Adjustment Note";

    public PrintDocumentType DocumentType => PrintDocumentType.StockAdjustment;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        await db.StockAdjustments.AsNoTracking().Where(a => a.Id == documentId).Select(a => new PrintDocumentHead(a.BranchId, a.AdjustmentNo, null, false)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var a = await db.StockAdjustments.AsNoTracking().Include(x => x.Product).Include(x => x.User).SingleAsync(x => x.Id == documentId, ct);
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, a.BranchId, [], ct);
        var decimals = ctx.BaseCurrency.DecimalPrecision;

        decimal value;
        var hasValue = true;
        if (a.Direction == AdjustmentDirection.Increase)
        {
            value = (a.EnteredUnitCost ?? 0m) * a.EnteredQuantity;
        }
        else
        {
            var drawn = await (from m in db.StockMovements.AsNoTracking()
                               join b in db.PurchaseBatches.AsNoTracking() on m.PurchaseBatchId equals b.Id
                               where m.ReferenceType == "StockAdjustment" && m.ReferenceId == a.Id
                               select new { m.QuantityBaseUnits, b.UnitCost }).ToListAsync(ct);
            hasValue = drawn.Count > 0; // a legacy decrease whose ledger rows carry no batch has no traceable cost
            value = drawn.Sum(d => Math.Abs(d.QuantityBaseUnits) * d.UnitCost);
        }

        var line = ChallanPrintSupport.Line(1, a.ProductName ?? a.Product.Name, null, a.EnteredQuantity, a.UnitCode, value, hasValue, decimals);
        var location = await db.StockLocations.AsNoTracking().SingleAsync(l => l.Id == a.StockLocationId, ct);
        var details = new List<PrintDetailDto>
        {
            new("Location", PrintBuilderCommon.LocationLabel(location)),
            new("Direction", a.Direction.ToString()),
            new("Type", Regex.Replace(a.Type.ToString(), "(?<=[a-z])(?=[A-Z])", " ")),
        };
        if (PrintBuilderCommon.Clean(a.Reason) is { } reason) details.Add(new PrintDetailDto("Reason", reason));

        var meta = new PrintMetaDto(a.AdjustmentNo, PrintBuilderCommon.IstDate(a.CreatedAt), ctx.BranchName, [], null, null, null, PrintBuilderCommon.FullName(a.User)) { Details = details };
        return ChallanPrintSupport.Assemble(DocumentType, context, ctx, Title, false, null, meta, [line], hasValue, [], false);
    }
}
