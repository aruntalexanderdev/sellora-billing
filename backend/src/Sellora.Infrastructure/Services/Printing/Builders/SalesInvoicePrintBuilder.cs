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
    private const string AuthorisedSignatory = "Authorised Signatory";

    public PrintDocumentType DocumentType => PrintDocumentType.SalesInvoice;

    public async Task<PrintDocumentHead?> FindHeadAsync(Guid documentId, CancellationToken ct = default) =>
        await db.SalesInvoices.AsNoTracking().Where(i => i.Id == documentId).Select(i => new PrintDocumentHead(i.BranchId, i.InvoiceNo)).FirstOrDefaultAsync(ct);

    public async Task<PrintDocumentDto> BuildAsync(Guid documentId, PrintBuildContext context, CancellationToken ct = default)
    {
        var invoice = await db.SalesInvoices.AsNoTracking().AsSplitQuery()
            .Include(i => i.Lines).ThenInclude(l => l.Taxes)
            .Include(i => i.Lines).ThenInclude(l => l.Product)
            .Include(i => i.Customer)
            .Include(i => i.CreatedByUser)
            .SingleAsync(i => i.Id == documentId, ct);
        var s = context.Settings;

        var companyId = db.CompanyContext.RequireCompanyId();
        var settings = await db.BusinessSettings.AsNoTracking().Include(b => b.BaseCurrency).SingleAsync(b => b.CompanyId == companyId, ct);
        var branch = await db.Branches.AsNoTracking().SingleAsync(b => b.Id == invoice.BranchId, ct);

        var stateIds = new[] { branch.StateId, settings.StateId, invoice.PlaceOfSupplyStateId }.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var stateNames = await db.States.AsNoTracking().Where(st => stateIds.Contains(st.Id)).ToDictionaryAsync(st => st.Id, st => st.Name, ct);
        string? StateName(Guid? id) => id is { } k && stateNames.TryGetValue(k, out var n) ? n : null;

        // ---- seller: branch override, then company ----
        var addressLines = new List<string>();
        var street = Clean(branch.AddressLine) ?? Clean(settings.AddressLine);
        if (street is not null) addressLines.Add(street);
        var cityState = string.Join(", ", new[] { Clean(branch.City) ?? Clean(settings.City), StateName(branch.StateId ?? settings.StateId) ?? Clean(branch.State) ?? Clean(settings.State) }.Where(x => x is not null));
        if (cityState.Length > 0) addressLines.Add(cityState);
        if (s.HeaderLines is { } header) addressLines.AddRange(header.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var seller = new PrintSellerDto(settings.BusinessName, addressLines, Clean(branch.Gstin) ?? Clean(settings.Gstin), Clean(branch.Phone) ?? Clean(settings.Phone),
            Clean(branch.Email) ?? Clean(settings.Email), settings.GstRegistrationType.ToString(), s.ShowLogo ? s.LogoId : null);

        // ---- party: the invoice snapshot; a walk-in sale prints no buyer block ----
        PrintPartyDto? party = null;
        if (!invoice.Customer.IsWalkIn)
        {
            var gstin = Clean(invoice.CustomerGstin);
            var partyLines = new[] { Clean(invoice.CustomerAddress) ?? (invoice.CustomerName is null ? Clean(invoice.Customer.Address) : null), Clean(invoice.CustomerStateName) }.Where(x => x is not null).Select(x => x!).ToList();
            // Customer GSTIN only decides whether the buyer GSTIN and place-of-supply lines appear (BR13).
            party = new PrintPartyDto(invoice.CustomerName ?? invoice.Customer.Name, partyLines, gstin, gstin is null ? null : StateName(invoice.PlaceOfSupplyStateId));
        }

        // ---- lines, taxes and totals as saved ----
        var lines = invoice.Lines.Select((l, i) => new PrintLineDto(i + 1, l.ProductName ?? l.Product.Name, Clean(l.HsnCode), l.Qty, l.UnitCode, l.UnitPrice, l.ListUnitPrice,
            l.Discount, l.TaxableValue, l.TaxRatePercent, l.TaxAmount, l.LineTotal)).ToList();

        var taxSummary = invoice.Lines
            .SelectMany(l => l.Taxes.Select(t => (Line: l, Tax: t)))
            .GroupBy(x => (x.Tax.ComponentCode, Rate: x.Tax.RatePercent ?? 0m))
            .Select(g => new PrintTaxSummaryDto(g.Key.ComponentCode, g.Key.Rate, g.Sum(x => x.Line.TaxableValue), g.Sum(x => x.Tax.TaxAmount)))
            .OrderBy(r => r.ComponentCode, StringComparer.Ordinal).ThenBy(r => r.Rate).ToList();

        var youSavedValue = invoice.Lines.Sum(l => l.ListUnitPrice is { } list && list > l.UnitPrice ? (list - l.UnitPrice) * l.Qty : 0m);
        var due = invoice.DueAmount;
        var totals = new PrintTotalsDto(invoice.TaxableTotal ?? invoice.Lines.Sum(l => l.TaxableValue), invoice.TaxTotal, invoice.BillDiscountAmount, invoice.BillCharges, null,
            invoice.GrandTotal, invoice.PaidAmount, due, s.ShowYouSaved && youSavedValue > 0 ? youSavedValue : null);

        var currency = settings.BaseCurrency;
        var words = AmountInWords.Convert(invoice.GrandTotal, CurrencyWords.For(currency.Code));

        // ---- optional blocks (BR8) ----
        PrintBankDto? bank = null;
        if (s.ShowBankDetails && new[] { s.BankName, s.BankAccountName, s.BankAccountNumber, s.BankIfsc, s.BankBranchName }.Any(x => x is not null))
            bank = new PrintBankDto(s.BankName, s.BankAccountName, s.BankAccountNumber, s.BankIfsc, s.BankBranchName);

        PrintUpiDto? upi = null;
        if (s.ShowUpiQr && s.UpiFinancialAccountId is { } accountId && due > 0)
        {
            var account = await db.FinancialAccounts.AsNoTracking().Where(a => a.Id == accountId && a.IsActive && (a.BranchId == null || a.BranchId == invoice.BranchId)).FirstOrDefaultAsync(ct);
            if (account is { UpiVpa: { Length: > 0 } vpa }) upi = new PrintUpiDto(vpa, Clean(account.UpiPayeeName) ?? settings.BusinessName, due); // PD-D25, OP-007: the amount due, omitted once paid
        }

        var createdBy = $"{invoice.CreatedByUser.FirstName} {invoice.CreatedByUser.LastName}".Trim();

        return new PrintDocumentDto(PrintFormats.ToSlug(DocumentType), context.Format, Title(settings.GstRegistrationType, invoice), context.CopyLabels, context.CopyNo,
            context.CopyNo >= 2, invoice.Status == SalesStatus.Cancelled, seller, party,
            new PrintMetaDto(invoice.InvoiceNo, invoice.InvoiceDate, branch.Name, null, null, null, null, createdBy),
            lines, taxSummary, totals, new PrintCurrencyDto(currency.Code, currency.Symbol, 1m), words, upi, bank,
            s.FooterText, s.ShowTerms ? s.TermsText : null, s.ShowSignature ? s.SignatureLabel ?? AuthorisedSignatory : null,
            new PrintColumnsDto(s.ShowHsn, false, s.ShowDiscount, s.ShowYouSaved));
    }

    /// <summary>BR13 / PD-D24: a regular registration issues a Tax Invoice; a composition seller, or a wholly exempt supply, a Bill of Supply.</summary>
    public static string Title(GstRegistrationType registration, SalesInvoice invoice) =>
        registration == GstRegistrationType.Composition || IsWhollyExempt(invoice) ? "Bill of Supply" : "Tax Invoice";

    /// <summary>Every saved line tax row is Exempt, NilRated or NonTaxable and the tax total is 0. Legacy rows (no tax rows, NULL treatment) count as taxable.</summary>
    public static bool IsWhollyExempt(SalesInvoice invoice) =>
        invoice.TaxTotal == 0 && invoice.Lines.Count > 0
        && invoice.Lines.All(l => l.Taxes.Count > 0 && l.Taxes.All(t => t.Treatment is TaxTreatment.Exempt or TaxTreatment.NilRated or TaxTreatment.NonTaxable));

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
