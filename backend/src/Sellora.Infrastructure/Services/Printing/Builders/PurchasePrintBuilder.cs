using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Purchase print model: a Goods Received Note (PD-D33). Supplier and product names come from the saved snapshots, falling back to the live master on rows not yet
/// backfilled (PD-D27). Amounts print in the document currency from the saved Original* values; when any line lacks them (a pre-TP-3 purchase) the whole
/// document prints in the base currency at rate 1 (PD-D34). UPI, bank and terms are not printed on purchases (PD-D36).
/// </summary>
public sealed class PurchasePrintBuilder(SelloraDbContext db) : IPrintDocumentBuilder
{
    public const string Title = "Goods Received Note";

    public PrintDocumentType DocumentType => PrintDocumentType.Purchase;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        await db.PurchaseOrders.AsNoTracking().Where(p => p.Id == documentId).Select(p => new PrintDocumentHead(p.BranchId, p.PurchaseNo, null, false)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var purchase = await db.PurchaseOrders.AsNoTracking().AsSplitQuery()
            .Include(p => p.Lines).ThenInclude(l => l.Taxes)
            .Include(p => p.Lines).ThenInclude(l => l.Product)
            .Include(p => p.Supplier)
            .Include(p => p.Currency)
            .Include(p => p.CreatedByUser)
            .SingleAsync(p => p.Id == documentId, ct);
        var s = context.Settings;
        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, purchase.BranchId, [purchase.PlaceOfSupplyStateId], ct);

        var seller = PrintBuilderCommon.BuildSeller(ctx, s);
        var party = await PrintBuilderCommon.BuildSupplierPartyAsync(db, purchase, ctx, ct);

        // PD-D34: document currency only when every line (and tax row) carries its Original* figures.
        var useDocument = purchase.Lines.Count > 0 && purchase.Lines.All(l =>
            l.OriginalRate != null && l.OriginalTaxableValue != null && l.OriginalTaxAmount != null && l.OriginalLineTotal != null
            && l.Taxes.All(t => t.OriginalTaxAmount != null));
        var currency = PrintBuilderCommon.BuildCurrency(ctx, useDocument ? purchase.Currency : null, purchase.ExchangeRateToBase);

        var lines = purchase.Lines.Select((l, i) => useDocument
            ? new PrintLineDto(i + 1, l.ProductName ?? l.Product.Name, PrintBuilderCommon.Clean(l.HsnCode), l.Qty, l.UnitCode, l.OriginalRate!.Value, null, l.OriginalDiscount ?? 0m,
                l.OriginalTaxableValue!.Value, l.TaxRatePercent, l.OriginalTaxAmount!.Value, l.OriginalLineTotal!.Value)
            : new PrintLineDto(i + 1, l.ProductName ?? l.Product.Name, PrintBuilderCommon.Clean(l.HsnCode), l.Qty, l.UnitCode, l.Rate, null, l.Discount,
                l.TaxableValue, l.TaxRatePercent, l.TaxAmount, l.LineTotal)).ToList();

        var taxSummary = PrintBuilderCommon.BuildTaxSummary(purchase.Lines.SelectMany(l => l.Taxes.Select(t => useDocument
            ? new PrintTaxRow(t.ComponentCode, t.RatePercent ?? 0m, l.OriginalTaxableValue!.Value, t.OriginalTaxAmount!.Value)
            : new PrintTaxRow(t.ComponentCode, t.RatePercent ?? 0m, l.TaxableValue, t.TaxAmount))));

        var totals = useDocument
            ? new PrintTotalsDto(purchase.Lines.Sum(l => l.OriginalTaxableValue!.Value), purchase.Lines.Sum(l => l.OriginalTaxAmount!.Value), purchase.OriginalBillDiscountAmount,
                purchase.OriginalBillCharges, null, purchase.OriginalGrandTotal, purchase.OriginalPaidAmount, purchase.OriginalDueAmount, null, purchase.OriginalReturnedAmount)
            : new PrintTotalsDto(purchase.TaxableTotal ?? purchase.Lines.Sum(l => l.TaxableValue), purchase.TaxTotal, purchase.BillDiscountAmount, purchase.BillCharges, null,
                purchase.GrandTotal, purchase.PaidAmount, purchase.DueAmount, null, purchase.ReturnedAmount);

        var references = new List<PrintReferenceDto>();
        if (PrintBuilderCommon.Clean(purchase.SupplierInvoiceNumber) is { } supplierInvoice) references.Add(new PrintReferenceDto("Supplier invoice", supplierInvoice, null));

        return new PrintDocumentDto(PrintFormats.ToSlug(DocumentType), context.Format, Title, context.CopyLabels, context.CopyNo, context.CopyNo >= 2,
            purchase.Status == PurchaseStatus.Cancelled, seller, party,
            new PrintMetaDto(purchase.PurchaseNo, purchase.PurchaseDate, ctx.BranchName, references, null, null, null, PrintBuilderCommon.FullName(purchase.CreatedByUser)),
            lines, taxSummary, totals, currency, AmountInWords.Convert(totals.Net, CurrencyWords.For(currency.Code)), null, null,
            s.FooterText, null, PrintBuilderCommon.SignatureLabel(s), new PrintColumnsDto(s.ShowHsn, false, s.ShowDiscount, false));
    }
}
