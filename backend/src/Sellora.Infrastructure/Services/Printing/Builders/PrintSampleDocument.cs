using Sellora.Domain.Entities;
using Sellora.Domain.Printing;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// The fixed sample document of the print settings preview. Only the seller header is real (the business / branch it previews); party, lines and totals are
/// demo data. Every settings-driven part goes through the same helpers and rules as the real builders (seller, bank, signature, columns, terms, challan value,
/// copy labels), so the preview shows exactly what the settings change.
/// </summary>
internal static class PrintSampleDocument
{
    public const string Number = "SAMPLE-0001";
    public const string CreatedBy = "Sample user";

    private sealed record SampleLine(string Name, string Hsn, decimal Qty, string Unit, decimal Rate, decimal? ListRate, decimal Discount, decimal TaxRate, decimal? Mrp = null);

    private static readonly SampleLine[] Lines =
    [
        new("Basmati Rice 5 kg", "1006", 2m, "BAG", 450m, 499m, 0m, 5m, 520m),
        new("Sunflower Oil 1 L", "1512", 3m, "BTL", 140m, 155m, 20m, 5m, 160m),
        new("Toothpaste 150 g", "3306", 1m, "PCS", 95m, 99m, 0m, 18m),
        new("Detergent Powder 1 kg", "3402", 2m, "PKT", 120m, null, 0m, 18m),
    ];

    /// <param name="upi">The UPI block for a sales invoice (looked up by the caller from the setting's account), else null.</param>
    public static PrintDocumentDto Build(PrintDocumentType type, PrintBuildContext context, PrintSellerContext ctx, Func<decimal, PrintUpiDto?> upi)
    {
        var s = context.Settings;
        var document = type switch
        {
            PrintDocumentType.SalesInvoice or PrintDocumentType.SalesReturn or PrintDocumentType.Purchase or PrintDocumentType.PurchaseReturn => Invoice(type, context, ctx, upi),
            PrintDocumentType.Expense => Voucher(context, ctx),
            _ => Challan(type, context, ctx),
        };
        return document with { PoweredBy = s.ShowPoweredBy };
    }

    private static PrintDocumentDto Invoice(PrintDocumentType type, PrintBuildContext context, PrintSellerContext ctx, Func<decimal, PrintUpiDto?> upi)
    {
        var s = context.Settings;
        var currency = PrintBuilderCommon.BuildCurrency(ctx, null, 1m);
        var decimals = currency.Decimals;
        var isReturn = type is PrintDocumentType.SalesReturn or PrintDocumentType.PurchaseReturn;
        var isSale = type is PrintDocumentType.SalesInvoice or PrintDocumentType.SalesReturn;

        var lines = new List<PrintLineDto>();
        var taxRows = new List<PrintTaxRow>();
        foreach (var (l, i) in Lines.Select((l, i) => (l, i)))
        {
            var discount = isReturn ? 0m : l.Discount;
            var taxable = Round(l.Qty * l.Rate - discount, decimals);
            var tax = Round(taxable * l.TaxRate / 100m, decimals);
            lines.Add(new PrintLineDto(i + 1, l.Name, l.Hsn, l.Qty, l.Unit, l.Rate, type == PrintDocumentType.SalesInvoice ? l.ListRate : null, discount, taxable, l.TaxRate, tax, taxable + tax) { Mrp = type == PrintDocumentType.SalesInvoice ? l.Mrp : null });
            var half = Round(tax / 2m, decimals);
            taxRows.Add(new PrintTaxRow("CGST", l.TaxRate / 2m, taxable, half));
            taxRows.Add(new PrintTaxRow("SGST", l.TaxRate / 2m, taxable, tax - half));
        }

        var taxableTotal = lines.Sum(l => l.TaxableValue);
        var taxTotal = lines.Sum(l => l.TaxAmount);
        var net = taxableTotal + taxTotal;
        decimal? youSaved = null;
        if (type == PrintDocumentType.SalesInvoice && s.ShowYouSaved)
        {
            var saved = Lines.Sum(l => SalesInvoicePrintBuilder.YouSaved(l.Mrp, l.Mrp is null ? null : l.Rate, l.ListRate, l.Rate, l.Qty));
            if (saved > 0) youSaved = saved;
        }
        var totals = isReturn
            ? new PrintTotalsDto(taxableTotal, taxTotal, 0m, 0m, null, net, 0m, 0m, null)
            : new PrintTotalsDto(taxableTotal, taxTotal, 0m, 0m, null, net, 0m, net, youSaved);

        var title = type switch
        {
            PrintDocumentType.SalesInvoice => ctx.Settings.GstRegistrationType == GstRegistrationType.Composition ? "Bill of Supply" : "Tax Invoice",
            PrintDocumentType.SalesReturn => SalesReturnPrintBuilder.Title,
            PrintDocumentType.Purchase => PurchasePrintBuilder.Title,
            _ => PurchaseReturnPrintBuilder.Title,
        };
        var party = isSale
            ? new PrintPartyDto("Customer", "Sample Customer", ["12 MG Road", "Kochi, Kerala"], "32ABCDE1234F1Z5", "Kerala")
            : new PrintPartyDto("Supplier", "Sample Supplier Pvt Ltd", ["Ernakulam", "Kerala"], "32PQRSX5678K1Z2", "Kerala");
        var references = new List<PrintReferenceDto>();
        var today = ctx.LocalDate(DateTimeOffset.UtcNow);
        if (type == PrintDocumentType.SalesReturn) references.Add(new PrintReferenceDto("Original invoice", "INV-0001", today));
        if (type == PrintDocumentType.Purchase) references.Add(new PrintReferenceDto("Supplier invoice", "SUP-1234", null));
        if (type == PrintDocumentType.PurchaseReturn) references.Add(new PrintReferenceDto("Original purchase", "PUR-0001", today));

        // As the real builders: bank, UPI and terms only on a sales invoice; discount column on invoices and purchases; you-saved only on a sales invoice.
        var isInvoice = type == PrintDocumentType.SalesInvoice;
        var columns = type switch
        {
            PrintDocumentType.SalesInvoice => new PrintColumnsDto(s.ShowHsn, s.ShowMrp && lines.Any(l => l.Mrp is not null), s.ShowDiscount, s.ShowYouSaved),
            PrintDocumentType.Purchase => new PrintColumnsDto(s.ShowHsn, false, s.ShowDiscount, false),
            _ => new PrintColumnsDto(s.ShowHsn, false, false, false),
        };

        return new PrintDocumentDto(PrintFormats.ToSlug(type), context.Format, title, context.CopyLabels, context.CopyNo, false, false,
            PrintBuilderCommon.BuildSeller(ctx, s), party, new PrintMetaDto(Number, today, ctx.BranchName, references, null, null, null, CreatedBy),
            lines, PrintBuilderCommon.BuildTaxSummary(taxRows), totals, currency, AmountInWords.Convert(net, CurrencyWords.For(currency.Code)),
            isInvoice ? upi(totals.Due) : null, isInvoice ? PrintBuilderCommon.BuildBank(s) : null,
            s.FooterText, isInvoice && s.ShowTerms ? s.TermsText : null, PrintBuilderCommon.SignatureLabel(s), columns);
    }

    private static PrintDocumentDto Challan(PrintDocumentType type, PrintBuildContext context, PrintSellerContext ctx)
    {
        var s = context.Settings;
        var decimals = ctx.BaseCurrency.DecimalPrecision;
        var today = ctx.LocalDate(DateTimeOffset.UtcNow);
        var destination = new PrintPartyDto("Consignee", "Kochi Warehouse", ["Kakkanad", "Kochi, Kerala"], "32ABCDE1234F2Z4", null);

        if (type == PrintDocumentType.StockAdjustment)
        {
            var line = ChallanPrintSupport.Line(1, Lines[0].Name, null, 3m, Lines[0].Unit, 3m * 410m, true, decimals);
            var adjMeta = new PrintMetaDto(Number, today, ctx.BranchName, [], null, null, null, CreatedBy)
            {
                Details = [new("Location", "Main Store (MAIN)"), new("Direction", "Decrease"), new("Type", "Damage"), new("Reason", "Sample reason")],
            };
            return ChallanPrintSupport.Assemble(type, context, ctx, StockAdjustmentPrintBuilder.Title, false, null, adjMeta, [line], true, [], false);
        }

        // Value = sample dispatch cost (rate × qty) shown only with ChallanShowValue, as the real challans do for a reader who may see the source cost.
        var showValue = s.ChallanShowValue;
        var group = type == PrintDocumentType.Shipment ? "CN-0001 → Kochi Warehouse" : null;
        var lines = Lines.Select((l, i) => ChallanPrintSupport.Line(i + 1, l.Name, l.Hsn, l.Qty, l.Unit, l.Qty * (l.Rate - 40m), showValue, decimals, group)).ToList();
        var details = new List<PrintDetailDto> { new("Vehicle", "KL-07-AB-1234"), new("Driver", "Sample Driver, 9800000000") };
        var meta = new PrintMetaDto(Number, today, ctx.BranchName, [], "Main Store (MAIN)", "Kochi Warehouse (KOCHI)", null, CreatedBy) { Details = details };

        var (title, party, labels) = type switch
        {
            PrintDocumentType.Shipment => (ShipmentPrintBuilder.Title, (PrintPartyDto?)null, (IReadOnlyList<string>)[]),
            PrintDocumentType.SendBack => (SendBackPrintBuilder.Title, destination, context.CopyLabels),
            PrintDocumentType.Consignment => (ConsignmentPrintBuilder.Title, destination, context.CopyLabels),
            _ => (StockTransferPrintBuilder.ChallanTitle, destination, context.CopyLabels),
        };
        return ChallanPrintSupport.Assemble(type, context, ctx, title, false, party, meta, lines, showValue, labels, s.ShowHsn);
    }

    private static PrintDocumentDto Voucher(PrintBuildContext context, PrintSellerContext ctx)
    {
        var s = context.Settings;
        var currency = PrintBuilderCommon.BuildCurrency(ctx, null, 1m);
        const decimal amount = 1250m;
        var line = new PrintLineDto(1, "Electricity – Sample notes", null, 1m, "", amount, null, 0m, amount, 0m, 0m, amount);
        var totals = new PrintTotalsDto(amount, 0m, 0m, 0m, null, amount, amount, 0m, null);
        var meta = new PrintMetaDto(Number, ctx.LocalDate(DateTimeOffset.UtcNow), ctx.BranchName, [new PrintReferenceDto("Reference", "BILL-5678", null)], null, null, null, CreatedBy)
        {
            Details = [new("Payment method", "Cash")],
        };
        return new PrintDocumentDto(PrintFormats.ToSlug(PrintDocumentType.Expense), context.Format, ExpensePrintBuilder.Title, [], context.CopyNo, false, false,
            PrintBuilderCommon.BuildSeller(ctx, s), null, meta, [line], [], totals, currency, AmountInWords.Convert(amount, CurrencyWords.For(currency.Code)), null, null,
            s.FooterText, null, PrintBuilderCommon.SignatureLabel(s), new PrintColumnsDto(false, false, false, false))
        {
            Layout = PrintLayout.Voucher,
        };
    }

    private static decimal Round(decimal v, int decimals) => Math.Round(v, decimals, MidpointRounding.AwayFromZero);
}
