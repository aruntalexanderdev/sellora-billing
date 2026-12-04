using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Sales return print model: a Credit Note. Customer, product names, HSN and tax % come from the original invoice's saved snapshots (PD-D38); a walk-in
/// invoice prints no customer block. Base currency. A return is never printed as cancelled.
/// </summary>
public sealed class SalesReturnPrintBuilder(SelloraDbContext db) : IPrintDocumentBuilder
{
    public const string Title = "Credit Note";

    public PrintDocumentType DocumentType => PrintDocumentType.SalesReturn;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        await db.SalesReturns.AsNoTracking().Where(r => r.Id == documentId).Select(r => new PrintDocumentHead(r.BranchId, r.ReturnNo, null, false)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var ret = await db.SalesReturns.AsNoTracking().AsSplitQuery()
            .Include(r => r.Lines).ThenInclude(l => l.Taxes)
            .Include(r => r.Lines).ThenInclude(l => l.SalesInvoiceLine).ThenInclude(l => l.Product)
            .Include(r => r.SalesInvoice).ThenInclude(i => i.Customer)
            .Include(r => r.CreatedByUser)
            .SingleAsync(r => r.Id == documentId, ct);
        var invoice = ret.SalesInvoice;
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, ret.BranchId, [invoice.PlaceOfSupplyStateId], ct);
        var currency = PrintBuilderCommon.BuildCurrency(ctx, null, 1m);

        var lines = ret.Lines.Select((l, i) =>
        {
            var original = l.SalesInvoiceLine;
            var rate = PrintBuilderCommon.ReturnRate(l.ProductUnitId == original.ProductUnitId, original.UnitPrice, l.TaxableValue, l.Qty, currency.Decimals);
            return new PrintLineDto(i + 1, original.ProductName ?? original.Product.Name, PrintBuilderCommon.Clean(original.HsnCode), l.Qty, l.UnitCode, rate, null, 0m,
                l.TaxableValue, original.TaxRatePercent, l.TaxAmount, l.LineTotal);
        }).ToList();

        var taxSummary = PrintBuilderCommon.BuildTaxSummary(ret.Lines.SelectMany(l => l.Taxes.Select(t => new PrintTaxRow(t.ComponentCode, t.RatePercent ?? 0m, l.TaxableValue, t.TaxAmount))));
        var totals = new PrintTotalsDto(ret.TaxableTotal, ret.TaxTotal, 0m, 0m, null, ret.Total, 0m, 0m, null);

        return new PrintDocumentDto(PrintFormats.ToSlug(DocumentType), context.Format, Title, context.CopyLabels, context.CopyNo, context.CopyNo >= 2, false,
            PrintBuilderCommon.BuildSeller(ctx, s), PrintBuilderCommon.BuildCustomerParty(invoice, ctx),
            new PrintMetaDto(ret.ReturnNo, ret.ReturnDate, ctx.BranchName, [new PrintReferenceDto("Original invoice", invoice.InvoiceNo, invoice.InvoiceDate)], null, null, null,
                PrintBuilderCommon.FullName(ret.CreatedByUser)),
            lines, taxSummary, totals, currency, AmountInWords.Convert(ret.Total, CurrencyWords.For(currency.Code)), null, null,
            s.FooterText, null, PrintBuilderCommon.SignatureLabel(s), new PrintColumnsDto(s.ShowHsn, false, false, false));
    }
}
