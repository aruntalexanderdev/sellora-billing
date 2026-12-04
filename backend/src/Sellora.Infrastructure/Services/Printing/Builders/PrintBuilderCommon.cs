using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Printing;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services.Printing.Builders;

/// <summary>The seller-side facts every print model needs, read once per build: business settings (with base currency), the document's branch and state names.</summary>
public sealed class PrintSellerContext(BusinessSettings settings, Branch branch, IReadOnlyDictionary<Guid, string> stateNames)
{
    public BusinessSettings Settings { get; } = settings;
    public Branch Branch { get; } = branch;
    public Currency BaseCurrency => Settings.BaseCurrency;
    public string? StateName(Guid? id) => id is { } k && stateNames.TryGetValue(k, out var n) ? n : null;
}

/// <summary>One saved tax row with the taxable value of its line, in the currency the document prints in.</summary>
public readonly record struct PrintTaxRow(string ComponentCode, decimal Rate, decimal Taxable, decimal Tax);

/// <summary>Parts shared by all document builders (PD-D39): the seller header, the tax summary, the bank block and small helpers. Nothing here recomputes saved money.</summary>
public static class PrintBuilderCommon
{
    public const string AuthorisedSignatory = "Authorised Signatory";

    public static async Task<PrintSellerContext> LoadSellerContextAsync(SelloraDbContext db, Guid branchId, IEnumerable<Guid?> extraStateIds, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var settings = await db.BusinessSettings.AsNoTracking().Include(b => b.BaseCurrency).SingleAsync(b => b.CompanyId == companyId, ct);
        var branch = await db.Branches.AsNoTracking().SingleAsync(b => b.Id == branchId, ct);
        var stateIds = new[] { branch.StateId, settings.StateId }.Concat(extraStateIds).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var stateNames = await db.States.AsNoTracking().Where(st => stateIds.Contains(st.Id)).ToDictionaryAsync(st => st.Id, st => st.Name, ct);
        return new PrintSellerContext(settings, branch, stateNames);
    }

    /// <summary>Seller header: branch override, then company; the print-settings header lines follow the address.</summary>
    public static PrintSellerDto BuildSeller(PrintSellerContext ctx, EffectivePrintSettings s)
    {
        var branch = ctx.Branch;
        var settings = ctx.Settings;
        var addressLines = new List<string>();
        var street = Clean(branch.AddressLine) ?? Clean(settings.AddressLine);
        if (street is not null) addressLines.Add(street);
        var cityState = string.Join(", ", new[] { Clean(branch.City) ?? Clean(settings.City), ctx.StateName(branch.StateId ?? settings.StateId) ?? Clean(branch.State) ?? Clean(settings.State) }.Where(x => x is not null));
        if (cityState.Length > 0) addressLines.Add(cityState);
        if (s.HeaderLines is { } header) addressLines.AddRange(header.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return new PrintSellerDto(settings.BusinessName, addressLines, Clean(branch.Gstin) ?? Clean(settings.Gstin), Clean(branch.Phone) ?? Clean(settings.Phone),
            Clean(branch.Email) ?? Clean(settings.Email), settings.GstRegistrationType.ToString(), s.ShowLogo ? s.LogoId : null);
    }

    /// <summary>Totals per tax component and rate, from the saved tax rows.</summary>
    public static List<PrintTaxSummaryDto> BuildTaxSummary(IEnumerable<PrintTaxRow> rows) =>
        rows.GroupBy(x => (x.ComponentCode, x.Rate))
            .Select(g => new PrintTaxSummaryDto(g.Key.ComponentCode, g.Key.Rate, g.Sum(x => x.Taxable), g.Sum(x => x.Tax)))
            .OrderBy(r => r.ComponentCode, StringComparer.Ordinal).ThenBy(r => r.Rate).ToList();

    /// <summary>Bank block, when enabled and at least one field is set (BR8).</summary>
    public static PrintBankDto? BuildBank(EffectivePrintSettings s) =>
        s.ShowBankDetails && new[] { s.BankName, s.BankAccountName, s.BankAccountNumber, s.BankIfsc, s.BankBranchName }.Any(x => x is not null)
            ? new PrintBankDto(s.BankName, s.BankAccountName, s.BankAccountNumber, s.BankIfsc, s.BankBranchName)
            : null;

    /// <summary>The buyer block from an invoice's saved snapshot (PD-D29); none for a walk-in sale. Legacy rows without a snapshot fall back to the live customer.
    /// The buyer GSTIN decides whether the place-of-supply line appears (BR13). Needs <c>Customer</c> loaded.</summary>
    public static PrintPartyDto? BuildCustomerParty(SalesInvoice invoice, PrintSellerContext ctx)
    {
        if (invoice.Customer.IsWalkIn) return null;
        var gstin = Clean(invoice.CustomerGstin);
        var lines = new[] { Clean(invoice.CustomerAddress) ?? (invoice.CustomerName is null ? Clean(invoice.Customer.Address) : null), Clean(invoice.CustomerStateName) }
            .Where(x => x is not null).Select(x => x!).ToList();
        return new PrintPartyDto("Customer", invoice.CustomerName ?? invoice.Customer.Name, lines, gstin, gstin is null ? null : ctx.StateName(invoice.PlaceOfSupplyStateId));
    }

    /// <summary>The supplier block from a purchase's saved snapshot (PD-D27, PD-D40). A row not yet backfilled (no saved name) falls back to the live supplier. Needs <c>Supplier</c> loaded.</summary>
    public static async Task<PrintPartyDto> BuildSupplierPartyAsync(SelloraDbContext db, PurchaseOrder purchase, PrintSellerContext ctx, CancellationToken ct)
    {
        string name, city, gstin, stateName;
        if (purchase.SupplierName is { } saved)
        {
            name = saved; city = Clean(purchase.SupplierCity) ?? ""; gstin = Clean(purchase.SupplierGstin) ?? ""; stateName = Clean(purchase.SupplierStateName) ?? "";
        }
        else
        {
            var supplier = purchase.Supplier;
            name = supplier.Name; city = Clean(supplier.City) ?? ""; gstin = Clean(supplier.Gstin) ?? "";
            stateName = supplier.StateId is { } stateId ? await db.States.AsNoTracking().Where(st => st.Id == stateId).Select(st => st.Name).FirstOrDefaultAsync(ct) ?? "" : "";
        }
        var lines = new[] { city, stateName }.Where(x => x.Length > 0).ToList();
        var place = gstin.Length > 0 ? ctx.StateName(purchase.PlaceOfSupplyStateId) : null;
        return new PrintPartyDto("Supplier", name, lines, gstin.Length > 0 ? gstin : null, place);
    }

    /// <summary>Currency block: the document currency at its saved rate, or the base currency at rate 1.</summary>
    public static PrintCurrencyDto BuildCurrency(PrintSellerContext ctx, Currency? document, decimal rateToBase)
    {
        var baseCurrency = ctx.BaseCurrency;
        return document is null || document.Id == baseCurrency.Id
            ? new PrintCurrencyDto(baseCurrency.Code, baseCurrency.Symbol, 1m, baseCurrency.DecimalPrecision, baseCurrency.Code)
            : new PrintCurrencyDto(document.Code, document.Symbol, rateToBase, document.DecimalPrecision, baseCurrency.Code);
    }

    /// <summary>PD-D35: a return line shows the original line's saved rate when it is in the same product unit, otherwise taxable / qty rounded to the currency decimals (display only).</summary>
    public static decimal ReturnRate(bool sameUnit, decimal? originalRate, decimal taxable, decimal qty, int decimals) =>
        sameUnit && originalRate is { } r ? r : qty > 0 ? Math.Round(taxable / qty, decimals, MidpointRounding.AwayFromZero) : 0m;

    public static string? SignatureLabel(EffectivePrintSettings s) => s.ShowSignature ? s.SignatureLabel ?? AuthorisedSignatory : null;

    public static string FullName(User user) => $"{user.FirstName} {user.LastName}".Trim();

    public static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
