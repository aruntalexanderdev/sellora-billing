using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Sellora.Infrastructure.Services.Printing.Pdf;

/// <summary>A4 / A5 sheet. The line table header repeats on every page and the totals follow the last row (AC13). One page set per copy label.</summary>
internal sealed class InvoiceA4A5Template(PdfData d)
{
    private bool IsA5 => d.Doc.Format == Sellora.Domain.Printing.PrintFormat.A5;

    public IDocument Create() => Document.Create(container =>
    {
        foreach (var label in d.Doc.CopyLabels.Count == 0 ? [null] : d.Doc.CopyLabels.Select(l => (string?)l))
        {
            container.Page(page =>
            {
                page.Size(IsA5 ? PageSizes.A5 : PageSizes.A4);
                page.Margin(IsA5 ? 24 : 32);
                page.DefaultTextStyle(t => PdfStyles.Base(t, IsA5 ? 8f : 9f));
                if (d.Doc.IsCancelled) page.Foreground().AlignCenter().AlignMiddle().Rotate(-30).Text("CANCELLED").FontSize(IsA5 ? 60 : 80).Bold().FontColor(Colors.Red.Lighten3);
                page.Header().Element(c => Header(c, label));
                page.Content().PaddingTop(6).Element(Content);
                page.Footer().AlignCenter().Text(t =>
                {
                    t.DefaultTextStyle(x => x.FontSize(7.5f));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        }
    });

    private void Header(IContainer c, string? label)
    {
        var doc = d.Doc;
        c.Column(col =>
        {
            col.Item().Row(r =>
            {
                if (d.Logo is not null) r.ConstantItem(70).MaxHeight(50).Image(d.Logo).FitArea();
                r.RelativeItem().PaddingLeft(d.Logo is null ? 0 : 8).Column(s =>
                {
                    s.Item().Text(doc.Seller.Name).Bold().FontSize(IsA5 ? 12 : 15);
                    foreach (var line in doc.Seller.AddressLines) s.Item().Text(line);
                    if (doc.Seller.Gstin is { } gstin) s.Item().Text($"GSTIN: {gstin}");
                    var contact = string.Join("  |  ", new[] { doc.Seller.Phone, doc.Seller.Email }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    if (contact.Length > 0) s.Item().Text(contact);
                });
                r.ConstantItem(IsA5 ? 110 : 140).AlignRight().Column(s =>
                {
                    if (label is not null) s.Item().AlignRight().Text(label).Italic();
                    if (doc.IsReprint) s.Item().AlignRight().Text("DUPLICATE / REPRINT").Bold().FontColor(Colors.Red.Darken2);
                });
            });
            col.Item().PaddingTop(4).BorderTop(1).BorderBottom(1).PaddingVertical(3).AlignCenter().Text(doc.Title.ToUpperInvariant()).Bold().FontSize(IsA5 ? 11 : 13);
        });
    }

    private void Content(IContainer c)
    {
        var doc = d.Doc;
        var showHsn = doc.Columns.Hsn && doc.Lines.Any(l => l.Hsn is not null);
        var showDisc = doc.Columns.Discount;
        c.Column(col =>
        {
            col.Spacing(6);
            col.Item().Row(r =>
            {
                r.RelativeItem().Column(p =>
                {
                    if (doc.Party is { } party)
                    {
                        p.Item().Text(party.Label).SemiBold();
                        p.Item().Text(party.Name).Bold();
                        foreach (var line in party.AddressLines) p.Item().Text(line);
                        if (party.Gstin is { } pg) p.Item().Text($"GSTIN: {pg}");
                        if (party.PlaceOfSupply is { } pos) p.Item().Text($"Place of supply: {pos}");
                    }
                });
                r.ConstantItem(IsA5 ? 130 : 170).Column(m =>
                {
                    m.Item().Text($"No: {doc.Meta.Number}").Bold();
                    m.Item().Text($"Date: {doc.Meta.Date:dd-MM-yyyy}");
                    m.Item().Text($"Branch: {doc.Meta.BranchName}");
                    foreach (var reference in doc.Meta.References) m.Item().Text(PdfData.ReferenceLine(reference));
                    if (d.ExchangeRateLine() is { } fx) m.Item().Text(fx);
                    m.Item().Text($"By: {doc.Meta.CreatedBy}");
                });
            });

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(20);
                    cd.RelativeColumn(4);
                    if (showHsn) cd.ConstantColumn(IsA5 ? 40 : 50);
                    cd.ConstantColumn(IsA5 ? 44 : 54);
                    cd.ConstantColumn(IsA5 ? 44 : 54);
                    if (showDisc) cd.ConstantColumn(IsA5 ? 38 : 46);
                    cd.ConstantColumn(IsA5 ? 50 : 60);
                    cd.ConstantColumn(28);
                    cd.ConstantColumn(IsA5 ? 44 : 54);
                    cd.ConstantColumn(IsA5 ? 52 : 64);
                });
                table.Header(h =>
                {
                    HeadCell(h, "#", false);
                    HeadCell(h, "Item", false);
                    if (showHsn) HeadCell(h, "HSN", false);
                    HeadCell(h, "Qty", true);
                    HeadCell(h, "Rate", true);
                    if (showDisc) HeadCell(h, "Disc", true);
                    HeadCell(h, "Taxable", true);
                    HeadCell(h, "Tax%", true);
                    HeadCell(h, "Tax", true);
                    HeadCell(h, "Amount", true);
                });
                foreach (var l in doc.Lines)
                {
                    Cell(table, l.Sn.ToString(), false);
                    Cell(table, l.Name, false);
                    if (showHsn) Cell(table, l.Hsn ?? "", false);
                    Cell(table, $"{d.Qty(l.EnteredQty)} {l.UnitCode}", true);
                    Cell(table, d.Money(l.Rate), true);
                    if (showDisc) Cell(table, d.Money(l.Discount), true);
                    Cell(table, d.Money(l.TaxableValue), true);
                    Cell(table, $"{l.TaxRate:0.##}", true);
                    Cell(table, d.Money(l.TaxAmount), true);
                    Cell(table, d.Money(l.LineTotal), true);
                }
            });

            col.Item().ShowEntire().Column(foot =>
            {
                foot.Spacing(6);
                foot.Item().Row(r =>
                {
                    r.RelativeItem().Column(left =>
                    {
                        left.Spacing(3);
                        if (doc.TaxSummary.Count > 0)
                        {
                            left.Item().Table(t =>
                            {
                                t.ColumnsDefinition(cd => { cd.RelativeColumn(2); cd.RelativeColumn(); cd.RelativeColumn(2); cd.RelativeColumn(2); });
                                t.Header(h => { HeadCell(h, "Tax", false); HeadCell(h, "Rate", true); HeadCell(h, "Taxable", true); HeadCell(h, "Amount", true); });
                                foreach (var row in doc.TaxSummary)
                                {
                                    Cell(t, row.ComponentCode, false);
                                    Cell(t, $"{row.Rate:0.##}%", true);
                                    Cell(t, d.Money(row.Taxable), true);
                                    Cell(t, d.Money(row.Tax), true);
                                }
                            });
                        }
                        left.Item().Text($"Amount in words: {doc.AmountInWords}").SemiBold();
                        if (doc.Bank is { } bank)
                        {
                            left.Item().Text("Bank details").SemiBold();
                            if (bank.BankName is { } bn) left.Item().Text($"Bank: {bn}");
                            if (bank.AccountName is { } an) left.Item().Text($"A/c name: {an}");
                            if (bank.AccountNumber is { } acn) left.Item().Text($"A/c no: {acn}");
                            if (bank.Ifsc is { } ifsc) left.Item().Text($"IFSC: {ifsc}");
                            if (bank.Branch is { } br) left.Item().Text($"Branch: {br}");
                        }
                    });
                    r.ConstantItem(IsA5 ? 140 : 180).Column(t =>
                    {
                        var tot = doc.Totals;
                        Pair(t, "Taxable", tot.Taxable);
                        Pair(t, "Tax", tot.Tax);
                        if (tot.BillDiscount > 0) Pair(t, "Bill discount", tot.BillDiscount);
                        if (tot.Charges > 0) Pair(t, "Charges", tot.Charges);
                        if (tot.RoundOff is { } ro) Pair(t, "Round off", ro);
                        t.Item().BorderTop(1).PaddingTop(2).Row(r2 =>
                        {
                            r2.RelativeItem().Text("Total").Bold();
                            r2.AutoItem().Text($"{d.Symbol} {d.Money(tot.Net)}").Bold();
                        });
                        if (tot.Returned > 0) Pair(t, "Returned", tot.Returned);
                        if (d.ShowPaidDue)
                        {
                            Pair(t, "Paid", tot.Paid);
                            Pair(t, "Due", tot.Due);
                        }
                        if (tot.YouSaved is { } saved) t.Item().Text($"You saved {d.Symbol} {d.Money(saved)}").Bold();
                        if (d.Qr is not null)
                        {
                            t.Item().PaddingTop(4).AlignRight().Text($"Scan to pay {d.Symbol} {d.Money(doc.Upi!.Amount)}").FontSize(7);
                            t.Item().AlignRight().Width(70).Image(d.Qr).FitWidth();
                        }
                    });
                });
                if (doc.Terms is { } terms) foot.Item().Text($"Terms: {terms}").FontSize(7.5f);
                if (doc.Footer is { } footer) foot.Item().AlignCenter().Text(footer).FontSize(8);
                if (doc.SignatureLabel is { } sig) foot.Item().PaddingTop(24).AlignRight().Text(sig);
            });
        });
    }

    private void Pair(ColumnDescriptor col, string label, decimal value) =>
        col.Item().Row(r =>
        {
            r.RelativeItem().Text(label);
            r.AutoItem().Text(d.Money(value));
        });

    private static void HeadCell(TableCellDescriptor h, string text, bool right)
    {
        var cell = h.Cell().Background(Colors.Grey.Lighten3).BorderBottom(0.5f).Padding(2);
        (right ? cell.AlignRight() : cell).Text(text).SemiBold();
    }

    private static void Cell(TableDescriptor t, string text, bool right)
    {
        var cell = t.Cell().BorderBottom(0.25f).BorderColor(Colors.Grey.Lighten1).Padding(2);
        (right ? cell.AlignRight() : cell).Text(text);
    }
}
