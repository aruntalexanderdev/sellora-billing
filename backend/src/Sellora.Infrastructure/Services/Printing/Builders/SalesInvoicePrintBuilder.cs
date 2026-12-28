using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>
/// Sales invoice print model (P1). Everything printed is read from the saved invoice: entered qty, saved unit code, saved rates, tax rows and the party and
/// product-name snapshots (BR1, PD-D29); nothing is recomputed. The seller header is read at print time from the branch overrides then the business
/// settings. Legacy rows without a snapshot fall back to the live master name.
/// </summary>
public sealed class SalesInvoicePrintBuilder(SelloraDbContext db) : IPrintDocumentBuilder
{
    public PrintDocumentType DocumentType => PrintDocumentType.SalesInvoice;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        await db.SalesInvoices.AsNoTracking().Where(i => i.Id == documentId).Select(i => new PrintDocumentHead(i.BranchId, i.InvoiceNo, null, false)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var invoice = await db.SalesInvoices.AsNoTracking().AsSplitQuery()
            .Include(i => i.Lines).ThenInclude(l => l.Taxes)
            .Include(i => i.Lines).ThenInclude(l => l.Product)
            .Include(i => i.Customer)
            .Include(i => i.CreatedByUser)
            .SingleAsync(i => i.Id == documentId, ct);
        var s = context.Settings;

        var ctx = await PrintBuilderCommon.LoadSellerContextAsync(db, invoice.BranchId, [invoice.PlaceOfSupplyStateId], ct);
        var settings = ctx.Settings;

        var seller = PrintBuilderCommon.BuildSeller(ctx, s);

        // ---- party: the invoice snapshot; a walk-in sale prints no buyer block ----
        var party = PrintBuilderCommon.BuildCustomerParty(invoice, ctx);

        // ---- lines, taxes and totals as saved ----
        var lines = invoice.Lines.Select((l, i) => new PrintLineDto(i + 1, l.ProductName ?? l.Product.Name, Clean(l.HsnCode), l.Qty, l.UnitCode, l.UnitPrice, l.ListUnitPrice,
            l.Discount + l.OfferDiscount, l.TaxableValue, l.TaxRatePercent, l.TaxAmount, l.LineTotal)
        {
            Mrp = l.Mrp,
            Offer = l.OfferDiscount > 0 ? new PrintOfferDto(l.OfferName!, l.OfferDiscount) : null,
        }).ToList();

        var taxSummary = PrintBuilderCommon.BuildTaxSummary(invoice.Lines.SelectMany(l => l.Taxes.Select(t => new PrintTaxRow(t.ComponentCode, t.RatePercent ?? 0m, l.TaxableValue, t.TaxAmount))));

        // R3a (OQ6): a line with an MRP saves MRP minus the price it was checked at (tax-inclusive, after line discount); a line without one keeps the list basis.
        // R5a: the checked price of an MRP line already includes its line offer, so that offer is added only without an MRP; the bill offer is in neither.
        var youSavedValue = invoice.Lines.Sum(l => YouSaved(l.Mrp, l.MrpCheckUnitPrice, l.ListUnitPrice, l.UnitPrice, l.Qty) + (l.Mrp is null ? l.OfferDiscount : 0m) + l.BillOfferShare);
        var due = invoice.DueAmount;
        var totals = new PrintTotalsDto(invoice.TaxableTotal ?? invoice.Lines.Sum(l => l.TaxableValue), invoice.TaxTotal, invoice.BillDiscountAmount, invoice.BillCharges, null,
            invoice.GrandTotal, invoice.PaidAmount, due, s.ShowYouSaved && youSavedValue > 0 ? youSavedValue : null, invoice.ReturnedAmount)
        {
            BillOffer = invoice.BillOfferAmount > 0 ? new PrintOfferDto(invoice.BillOfferName!, invoice.BillOfferAmount) : null,
        };

        var currency = ctx.BaseCurrency;
        var words = AmountInWords.Convert(invoice.GrandTotal, CurrencyWords.For(currency.Code));

        // ---- optional blocks (BR8) ----
        var bank = PrintBuilderCommon.BuildBank(s);

        PrintUpiDto? upi = null;
        if (s.ShowUpiQr && s.UpiFinancialAccountId is { } accountId && due > 0)
        {
            var account = await db.FinancialAccounts.AsNoTracking().Where(a => a.Id == accountId && a.IsActive && (a.BranchId == null || a.BranchId == invoice.BranchId)).FirstOrDefaultAsync(ct);
            if (account is { UpiVpa: { Length: > 0 } vpa }) upi = new PrintUpiDto(vpa, Clean(account.UpiPayeeName) ?? settings.BusinessName, due); // PD-D25, OP-007: the amount due, omitted once paid
        }

        var createdBy = PrintBuilderCommon.FullName(invoice.CreatedByUser);
        // R3b-OQ10: the level name is printed only when the setting is on and the invoice has a level (pre-R3b invoices print nothing).
        var details = new List<PrintDetailDto>();
        if (s.ShowPriceLevel && invoice.PriceLevel is { } billLevel)
        {
            var levelName = await db.PriceLevels.AsNoTracking().Where(l => l.Code == billLevel).Select(l => l.Name).FirstOrDefaultAsync(ct) ?? billLevel.ToString();
            details.Add(new PrintDetailDto("Price level", levelName));
        }
        var references = await PaymentReferencesAsync(invoice.Id, ct);

        return new PrintDocumentDto(PrintFormats.ToSlug(DocumentType), context.Format, Title(settings.GstRegistrationType, invoice), context.CopyLabels, context.CopyNo,
            context.CopyNo >= 2, invoice.Status == SalesStatus.Cancelled, seller, party,
            new PrintMetaDto(invoice.InvoiceNo, invoice.InvoiceDate, ctx.BranchName, references, null, null, null, createdBy) { Details = details },
            lines, taxSummary, totals, new PrintCurrencyDto(currency.Code, currency.Symbol, 1m, currency.DecimalPrecision, currency.Code), words, upi, bank,
            s.FooterText, s.ShowTerms ? s.TermsText : null, PrintBuilderCommon.SignatureLabel(s),
            new PrintColumnsDto(s.ShowHsn, s.ShowMrp && lines.Any(l => l.Mrp is not null), s.ShowDiscount, s.ShowYouSaved));
    }

    /// <summary>"You saved" of one line (R3a-OQ6): <c>max(0, MRP - checked price) x qty</c> with an MRP, else <c>(list - price) x qty</c> when the list price was higher.</summary>
    public static decimal YouSaved(decimal? mrp, decimal? checkUnitPrice, decimal? listUnitPrice, decimal unitPrice, decimal qty) =>
        mrp is { } m
            ? Math.Max(0m, m - (checkUnitPrice ?? unitPrice)) * qty
            : listUnitPrice is { } list && list > unitPrice ? (list - unitPrice) * qty : 0m;

    /// <summary>
    /// UPI-D15/D25, CB-D7, PG-D18: one line per payment that is not reversed, with its proof: the UPI or bank transfer UTR, the card network,
    /// last 4 digits and approval code, or the gateway payment id when the gateway gave no UTR. Cash and reference-less payments print nothing.
    /// </summary>
    private async Task<List<PrintReferenceDto>> PaymentReferencesAsync(Guid invoiceId, CancellationToken ct)
    {
        var payments = await db.SalesPayments.AsNoTracking()
            .Where(p => p.SalesInvoiceId == invoiceId && p.Kind == PaymentEntryKind.Payment)
            .Where(p => !db.SalesPayments.Any(r => r.ReversesPaymentId == p.Id))
            .OrderBy(p => p.CreatedAt)
            .Select(p => new
            {
                p.PaymentMethod, p.Reference, p.CardNetwork, p.CardLast4, p.PaymentDate, p.Provider,
                GatewayUtr = p.GatewayPaymentId == null ? null : db.GatewayPayments.Where(g => g.Id == p.GatewayPaymentId).Select(g => g.Utr).FirstOrDefault(),
                GatewayId = p.GatewayPaymentId == null ? null : db.GatewayPayments.Where(g => g.Id == p.GatewayPaymentId).Select(g => g.ProviderPaymentId).FirstOrDefault(),
            })
            .ToListAsync(ct);

        var references = new List<PrintReferenceDto>();
        foreach (var p in payments)
        {
            var reference = Clean(p.Reference) ?? Clean(p.GatewayUtr);
            switch (p.PaymentMethod)
            {
                case PaymentMethod.Card:
                    var card = string.Join(" ", new[] { p.CardNetwork?.ToString(), p.CardLast4 is { } last4 ? "****" + last4 : null, reference is null ? null : "Auth " + reference }.Where(x => x is not null));
                    if (card.Length > 0) references.Add(new PrintReferenceDto("Card", card, p.PaymentDate));
                    else if (Clean(p.GatewayId) is { } cardId) references.Add(new PrintReferenceDto($"{p.Provider} payment", cardId, p.PaymentDate));
                    break;
                case PaymentMethod.Upi or PaymentMethod.BankTransfer:
                    var type = p.PaymentMethod == PaymentMethod.Upi ? "UPI UTR" : "Bank transfer UTR";
                    if (reference is not null) references.Add(new PrintReferenceDto(type, reference, p.PaymentDate));
                    else if (Clean(p.GatewayId) is { } id) references.Add(new PrintReferenceDto($"{p.Provider} payment", id, p.PaymentDate));
                    break;
            }
        }
        return references;
    }

    /// <summary>BR13 / PD-D24: a regular registration issues a Tax Invoice; a composition seller, or a wholly exempt supply, a Bill of Supply.</summary>
    public static string Title(GstRegistrationType registration, SalesInvoice invoice) =>
        registration == GstRegistrationType.Composition || IsWhollyExempt(invoice) ? "Bill of Supply" : "Tax Invoice";

    /// <summary>Every saved line tax row is Exempt, NilRated or NonTaxable and the tax total is 0. Legacy rows (no tax rows, NULL treatment) count as taxable.</summary>
    public static bool IsWhollyExempt(SalesInvoice invoice) =>
        invoice.TaxTotal == 0 && invoice.Lines.Count > 0
        && invoice.Lines.All(l => l.Taxes.Count > 0 && l.Taxes.All(t => t.Treatment is TaxTreatment.Exempt or TaxTreatment.NilRated or TaxTreatment.NonTaxable));

    private static string? Clean(string? v) => PrintBuilderCommon.Clean(v);
}
