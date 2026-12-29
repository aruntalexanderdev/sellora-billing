using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Sellora.Domain.Printing;

namespace Sellora.Infrastructure.Services.Printing.Pdf;

/// <summary>Thermal roll (80 or 112 mm wide, continuous length). Long item names wrap in full (AC12). One page per copy label.</summary>
internal sealed class ThermalTemplate(PdfData d, float widthMm)
{
    public IDocument Create() => Document.Create(container =>
    {
        foreach (var label in d.Doc.CopyLabels.Count == 0 ? [null] : d.Doc.CopyLabels.Select(l => (string?)l))
        {
            container.Page(page =>
            {
                page.ContinuousSize(widthMm, Unit.Millimetre);
                page.MarginHorizontal(3, Unit.Millimetre);
                page.MarginVertical(4, Unit.Millimetre);
                page.DefaultTextStyle(t => PdfStyles.Base(t, widthMm >= 100 ? 9f : 8f));
                if (d.Doc.IsCancelled) page.Foreground().AlignCenter().AlignMiddle().Rotate(-30).Text("CANCELLED").FontSize(28).Bold().FontColor(Colors.Red.Lighten2);
                page.Content().Column(col => Body(col, label));
            });
        }
    });

    private void Body(ColumnDescriptor col, string? label)
    {
        var doc = d.Doc;
        col.Spacing(2);
        if (d.Logo is not null) col.Item().AlignCenter().MaxHeight(14, Unit.Millimetre).Image(d.Logo).FitArea();
        col.Item().AlignCenter().Text(doc.Seller.Name).Bold().FontSize(widthMm >= 100 ? 12 : 10.5f);
        foreach (var line in doc.Seller.AddressLines) col.Item().AlignCenter().Text(line);
        if (doc.Seller.Gstin is { } gstin) col.Item().AlignCenter().Text($"GSTIN: {gstin}");
        if (doc.Seller.Phone is { } phone) col.Item().AlignCenter().Text($"Ph: {phone}");
        Rule(col);
        col.Item().AlignCenter().Text(doc.Title.ToUpperInvariant()).Bold();
        if (label is not null) col.Item().AlignCenter().Text(label).Italic();
        if (doc.IsReprint) col.Item().AlignCenter().Text("DUPLICATE / REPRINT").Bold();
        col.Item().Row(r =>
        {
            r.RelativeItem().Text($"No: {doc.Meta.Number}");
            r.AutoItem().Text(doc.Meta.Date.ToString("dd-MM-yyyy"));
        });
        foreach (var reference in doc.Meta.References) col.Item().Text(PdfData.ReferenceLine(reference));
        if (d.ExchangeRateLine() is { } fx) col.Item().Text(fx);
        if (doc.Party is { } party)
        {
            col.Item().Text($"{party.Label}:");
            col.Item().Text(party.Name).SemiBold();
            foreach (var line in party.AddressLines) col.Item().Text(line);
            if (party.Gstin is { } pg) col.Item().Text($"GSTIN: {pg}");
            if (party.PlaceOfSupply is { } pos) col.Item().Text($"Place of supply: {pos}");
        }
        Rule(col);

        foreach (var l in doc.Lines)
        {
            col.Item().Text($"{l.Sn}. {l.Name}").SemiBold();
            if (doc.Columns.Hsn && l.Hsn is { } hsn) col.Item().Text($"HSN {hsn}").FontSize(7);
            col.Item().Row(r =>
            {
                r.RelativeItem().Text($"{d.Qty(l.EnteredQty)} {l.UnitCode} x {d.Money(l.Rate)}");
                r.AutoItem().Text(d.Money(l.LineTotal));
            });
            if (doc.Columns.Mrp && l.Mrp is { } lineMrp) col.Item().Text($"MRP {d.Money(lineMrp)}").FontSize(7);
            if (l.Offer is { } offer) col.Item().Text($"{offer.Name} -{d.Money(offer.Amount)}").FontSize(7);
            var manual = l.Discount - (l.Offer?.Amount ?? 0m); // the offer has its own row
            if (doc.Columns.Discount && manual > 0) col.Item().Text($"Discount {d.Money(manual)}").FontSize(7);
        }
        Rule(col);

        var t = doc.Totals;
        Pair(col, "Taxable", t.Taxable);
        foreach (var row in doc.TaxSummary) Pair(col, $"{row.ComponentCode} {row.Rate:0.##}%", row.Tax);
        if (t.BillOffer is { } billOffer) Pair(col, billOffer.Name, -billOffer.Amount);
        if (t.BillDiscount > 0) Pair(col, "Bill discount", t.BillDiscount);
        if (t.Charges > 0) Pair(col, "Charges", t.Charges);
        if (t.RoundOff is { } ro) Pair(col, "Round off", ro);
        col.Item().Row(r =>
        {
            r.RelativeItem().Text("TOTAL").Bold();
            r.AutoItem().Text($"{d.Symbol} {d.Money(t.Net)}").Bold();
        });
        if (t.Returned > 0) Pair(col, "Returned", t.Returned);
        if (d.ShowPaidDue)
        {
            Pair(col, "Paid", t.Paid);
            Pair(col, "Due", t.Due);
        }
        if (t.YouSaved is { } saved) col.Item().AlignCenter().Text($"You saved {d.Symbol} {d.Money(saved)}").Bold();
        col.Item().Text(doc.AmountInWords).FontSize(7.5f);

        if (doc.Bank is { } bank)
        {
            Rule(col);
            if (bank.BankName is { } bn) col.Item().Text($"Bank: {bn}");
            if (bank.AccountName is { } an) col.Item().Text($"A/c name: {an}");
            if (bank.AccountNumber is { } acn) col.Item().Text($"A/c no: {acn}");
            if (bank.Ifsc is { } ifsc) col.Item().Text($"IFSC: {ifsc}");
            if (bank.Branch is { } br) col.Item().Text($"Branch: {br}");
        }
        if (d.Qr is not null)
        {
            col.Item().AlignCenter().Text($"Scan to pay {d.Symbol} {d.Money(doc.Upi!.Amount)}").FontSize(7);
            col.Item().AlignCenter().Width(32, Unit.Millimetre).Image(d.Qr).FitWidth();
        }
        if (doc.Terms is { } terms) { Rule(col); col.Item().Text(terms).FontSize(7); }
        if (doc.Footer is { } footer) col.Item().AlignCenter().Text(footer).FontSize(7.5f);
        if (doc.SignatureLabel is { } sig) col.Item().PaddingTop(14).AlignRight().Text(sig).FontSize(7);
        if (doc.PoweredBy) InvoiceA4A5Template.PoweredBy(col.Item().PaddingTop(3), SelloraMark.Mono, 6f);
    }

    private void Pair(ColumnDescriptor col, string label, decimal value) =>
        col.Item().Row(r =>
        {
            r.RelativeItem().Text(label);
            r.AutoItem().Text(d.Money(value));
        });

    private static void Rule(ColumnDescriptor col) => col.Item().PaddingVertical(1).LineHorizontal(0.5f).LineColor(Colors.Grey.Darken2);
}
