using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Purchase return print model: a Debit Note. Supplier, product names, HSN and tax % come from the original purchase's saved snapshots (PD-D38). Prints in the
/// original purchase's currency from the saved Original* values, or in base currency at rate 1 when any return line lacks them (PD-D34). Never cancelled.
/// </summary>
public sealed class PurchaseReturnPrintBuilder(SelloraDbContext db) : IPrintDocumentBuilder
{
    public const string Title = "Debit Note";

    public PrintDocumentType DocumentType => PrintDocumentType.PurchaseReturn;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        await db.PurchaseReturns.AsNoTracking().Where(r => r.Id == documentId).Select(r => new PrintDocumentHead(r.BranchId, r.ReturnNo, null, false)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var ret = await db.PurchaseReturns.AsNoTracking().AsSplitQuery()
            .Include(r => r.Lines).ThenInclude(l => l.Taxes)
            .Include(r => r.Lines).ThenInclude(l => l.PurchaseOrderLine).ThenInclude(l => l.Product)
            .Include(r => r.PurchaseOrder).ThenInclude(p => p.Supplier)
            .Include(r => r.PurchaseOrder).ThenInclude(p => p.Currency)
            .Include(r => r.CreatedByUser)
            .SingleAsync(r => r.Id == documentId, ct);
        var purchase = ret.PurchaseOrder;
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, ret.BranchId, [purchase.PlaceOfSupplyStateId], ct);

        var useDocument = ret.Lines.Count > 0 && ret.Lines.All(l => l.OriginalTaxableValue != null && l.OriginalTaxAmount != null && l.Taxes.All(t => t.OriginalTaxAmount != null));
        var currency = PrintBuilderCommon.BuildCurrency(ctx, useDocument ? purchase.Currency : null, purchase.ExchangeRateToBase);

        var lines = ret.Lines.Select((l, i) =>
        {
            var original = l.PurchaseOrderLine;
            var taxable = useDocument ? l.OriginalTaxableValue!.Value : l.TaxableValue;
            var tax = useDocument ? l.OriginalTaxAmount!.Value : l.TaxAmount;
            var rate = PrintBuilderCommon.ReturnRate(l.ProductUnitId == original.ProductUnitId, useDocument ? original.OriginalRate : original.Rate, taxable, l.Qty, currency.Decimals);
            return new PrintLineDto(i + 1, original.ProductName ?? original.Product.Name, PrintBuilderCommon.Clean(original.HsnCode), l.Qty, l.UnitCode, rate, null, 0m,
                taxable, original.TaxRatePercent, tax, taxable + tax);
        }).ToList();

        var taxSummary = PrintBuilderCommon.BuildTaxSummary(ret.Lines.SelectMany(l => l.Taxes.Select(t => useDocument
            ? new PrintTaxRow(t.ComponentCode, t.RatePercent ?? 0m, l.OriginalTaxableValue!.Value, t.OriginalTaxAmount!.Value)
            : new PrintTaxRow(t.ComponentCode, t.RatePercent ?? 0m, l.TaxableValue, t.TaxAmount))));

        var totals = useDocument
            ? new PrintTotalsDto(lines.Sum(l => l.TaxableValue), lines.Sum(l => l.TaxAmount), 0m, 0m, null, ret.OriginalTotal, 0m, 0m, null)
            : new PrintTotalsDto(ret.TaxableTotal, ret.TaxTotal, 0m, 0m, null, ret.Total, 0m, 0m, null);

        var references = new List<PrintReferenceDto> { new("Against purchase", purchase.PurchaseNo, purchase.PurchaseDate) };
        if (PrintBuilderCommon.Clean(purchase.SupplierInvoiceNumber) is { } supplierInvoice) references.Add(new PrintReferenceDto("Supplier invoice", supplierInvoice, null));

        return new PrintDocumentDto(PrintFormats.ToSlug(DocumentType), context.Format, Title, context.CopyLabels, context.CopyNo, context.CopyNo >= 2, false,
            PrintBuilderCommon.BuildSeller(ctx, s), await PrintBuilderCommon.BuildSupplierPartyAsync(db, purchase, ctx, ct),
            new PrintMetaDto(ret.ReturnNo, ret.ReturnDate, ctx.BranchName, references, null, null, null, PrintBuilderCommon.FullName(ret.CreatedByUser)),
            lines, taxSummary, totals, currency, AmountInWords.Convert(totals.Net, CurrencyWords.For(currency.Code)), null, null,
            s.FooterText, null, PrintBuilderCommon.SignatureLabel(s), new PrintColumnsDto(s.ShowHsn, false, false, false));
    }
}
