using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Sales;
using Sellora.Domain.Taxes;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <inheritdoc cref="ISalePreviewService"/>
public class SalePreviewService(SelloraDbContext db, ITaxResolver resolver, IEffectivePermissionService? permissions = null, IBusinessClock? businessClock = null) : ISalePreviewService
{
    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);

    private async Task<bool> MayChangePricesAsync(Guid branchId, CancellationToken ct)
    {
        if (permissions is null) return false;
        var set = await permissions.GetCurrentAsync(ct);
        return set.HasCompanyLevel("Sales.PriceOverride") || set.HasAtBranch("Sales.PriceOverride", branchId);
    }

    public async Task<SalePreview> PreviewAsync(SalePreviewInput input, CancellationToken ct = default)
    {
        if (input.Lines.Count == 0) throw new DomainValidationException("lines", "Add at least one item.");
        if (input.Lines.Count > TaxCalculator.MaxLines) throw new DomainValidationException("lines", $"A document can have at most {TaxCalculator.MaxLines} lines.");

        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(c => c.Id == input.CustomerId, ct)
            ?? throw new DomainValidationException("customerId", "Select a valid customer.");
        if (!customer.IsActive) throw new DomainValidationException("customerId", "This customer is inactive.");

        var branch = await BranchRules.ResolveWorkingBranchAsync(db, ct);
        var defaultLevel = customer.IsWalkIn ? PriceLevel.Retail : customer.DefaultPriceLevel;
        var level = input.PriceLevel ?? defaultLevel;
        var companyLevel = await StockLocationRules.HasCompanyLevelAsync(permissions, "Sales.Create", ct);
        var locationId = await StockLocationRules.ResolveAsync(db, PostingKind.Sale, input.StockLocationId, branch.Id, companyLevel, ct);

        var company = await db.GetCurrentCompanySettingsAsync(ct);
        var precision = company.BaseCurrencyDecimalPrecision;
        var companyId = db.CompanyContext.RequireCompanyId();
        var settings = await db.BusinessSettings.AsNoTracking().Where(s => s.CompanyId == companyId).SingleAsync(ct);

        // As entered: the price permissions belong to the save, so a price the caller may not use is priced here and refused there (the POS marks the line itself).
        var lines = input.Lines.Select(l => new SaleLineInput(l.ProductId, l.ProductUnitId, l.Qty, l.UnitPrice, l.Discount, OverridePrice: true)).ToList();
        var errors = new List<FieldError>();
        var data = await SalePricing.LoadAsync(db, lines, branch.Id, ct);
        var prepared = SalePricing.PrepareLines(lines, data, canOverridePrice: true, precision, branch.Id, level, defaultLevel, errors);
        if (errors.Count > 0) throw new DomainValidationException(errors);

        var place = await resolver.ResolvePlaceOfSupplyAsync(TaxDirection.Sale, branch.Id, customer.Id, ct);
        var productIds = lines.Select(l => l.ProductId).ToList();
        var rates = await resolver.ResolveRateSetsAsync(TaxDirection.Sale, place.CountryId, input.InvoiceDate, productIds, "lines", ct);
        var hsnErrors = HsnRules.DocumentErrors(settings.HsnRequiredFrom, input.InvoiceDate, productIds, rates);
        if (hsnErrors.Count > 0) throw new DomainValidationException(hsnErrors);

        // BR19: offers stop at cost, so a caller free to vary prices and discounts here could work out the cost. Without the price permission such a cart, which the save refuses anyway, is priced
        // without offers.
        var mayChangePrices = await MayChangePricesAsync(branch.Id, ct);
        var changed = !mayChangePrices && prepared.Any(l => l.Input.Discount > 0 || (l.ListPrice is { } list && list != l.Input.UnitPrice));
        var offers = changed ? null : new SaleOffers(await SaleOffers.LoadAsync(db, clock, clock.UtcNow, branch.Id, level, input.InvoiceDate, ct), place, rates, settings, precision);
        var parts = await SalePricing.PlanAndSplitAsync(db, locationId, prepared, canOverridePrice: true, precision, allowShortage: true, ct, offers);
        if (offers is not null && !mayChangePrices && parts.Any(p => !p.AtReferencePrice)) // a line without a list price: its MRP is known only now
        {
            offers = null;
            parts = await SalePricing.PlanAndSplitAsync(db, locationId, prepared, canOverridePrice: true, precision, allowShortage: true, ct);
        }
        parts = SalePricing.CheckMrp(parts, place, rates, settings, precision, canOverridePrice: true, enforce: false);

        var discountField = input.BillDiscountPercent is not null ? "billDiscountPercent" : "billDiscountAmount";
        var bill = SalePricing.CalculateBill(input.BillDiscountPercent, input.BillDiscountAmount, input.BillCharges, discountField, place, rates, parts, settings, precision, offers);
        var calc = bill.Tax;
        SalesTaxRules.EnsureBillDiscountCap(calc, settings.MaxBillDiscountPercent, precision, discountField);

        var taxLines = new List<TaxPreviewLine>();
        var warnings = place.Warnings.Select(w => new TaxPreviewWarning("customerId", w)).ToList();
        var warnedProducts = new HashSet<Guid>();
        for (var k = 0; k < parts.Count; k++)
        {
            var part = parts[k];
            var r = rates[part.Product.Id];
            taxLines.Add(new TaxPreviewLine(
                part.Index, part.Product.Id, part.Product.Name, part.Unit.Id, part.Unit.Unit.ShortCode, part.BaseQty, r.Rates.ProfileId, r.ProfileCode, r.ProfileName,
                r.Rates.VersionId, r.VersionEffectiveFrom, r.Source, r.SourceName, r.HsnCode, r.HsnSource, calc.Lines[k]));
            if (r.HsnWarning && r.HsnWarningMessage is { } message && warnedProducts.Add(part.Product.Id)) warnings.Add(new TaxPreviewWarning($"lines[{part.Index}].hsnCode", message));
        }

        return new SalePreview(
            new TaxDocumentPreview(TaxDirection.Sale, place.Place, place.Regime, place.CountryId, company.BaseCurrencyCode, precision, calc, taxLines, warnings),
            parts.Select(p => new SalePreviewLine(p.Input.Qty, p.Input.UnitPrice, p.Mrp?.Snapshot, p.AboveMrp, p.StockShort)
            {
                Offer = p.OfferDiscount > 0 ? new SalePreviewOffer(p.Offer!.Id, p.Offer.Name, p.Offer.Kind, p.Offer.Value, p.OfferDiscount) : null,
            }).ToList())
        {
            BillOffer = bill.BillOffer is { } b ? new SalePreviewOffer(b.Offer.Id, b.Offer.Name, b.Offer.Kind, b.Offer.Value, b.Amount) : null,
            NextBillOffer = bill.NextBillOffer is { } n ? new SalePreviewNextOffer(n.Name, n.Missing) : null,
        };
    }
}
