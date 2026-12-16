using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

[ApiController]
[Route("api/v1/pricing")]
[Authorize(Policy = "Inventory.Price")]
public class PricingController(SelloraDbContext db, IPricingService pricingService, IEffectivePermissionService effectivePermissions, ITaxResolver taxResolver) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PricingRowDto>>> List([FromQuery] string? search, CancellationToken ct)
    {
        var query = db.ProductUnits
            .Include(u => u.Unit)
            .Include(u => u.Product).ThenInclude(p => p.BaseUnit)
            .Where(u => u.IsActive && u.IsSellable && u.Product.IsActive)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            query = query.Where(u => u.Product.Name.ToLower().Contains(s) || u.Product.Sku.ToLower().Contains(s));
        }

        var units = await query.OrderBy(u => u.Product.Name).ThenBy(u => u.ProductId).ThenBy(u => u.SortOrder).ToListAsync(ct);
        var unitIds = units.Select(u => u.Id).ToList();
        var productIds = units.Select(u => u.ProductId).Distinct().ToList();

        var taxes = await SalesTaxLookup.ForCompanyAsync(db, taxResolver, productIds, ct);

        var currentPrices = await db.SellingPrices
            .Where(p => unitIds.Contains(p.ProductUnitId) && p.EffectiveTo == null)
            .ToDictionaryAsync(p => p.ProductUnitId, p => p.Price, ct);

        // Phase 8: company weighted average over the per-location rows: sum(qty x avg) / sum(qty); with nothing on hand, the highest stored average.
        // Phase 01 (G4): cost is derived only from the locations the caller may see (branch access + Inventory.View scope + company-level locations).
        var visibleLocations = (await StockVisibility.LoadForBalancesAsync(db, effectivePermissions, "Inventory.View", ct)).Ids.ToList();
        var stockRows = await db.StockItems
            .Where(s => productIds.Contains(s.ProductId) && visibleLocations.Contains(s.StockLocationId))
            .Select(s => new { s.ProductId, s.QuantityOnHand, s.AverageCost })
            .ToListAsync(ct);
        var avgCosts = stockRows.GroupBy(s => s.ProductId).ToDictionary(
            g => g.Key,
            g => StockVisibility.WeightedAverage(g.Sum(s => s.QuantityOnHand), g.Sum(s => s.QuantityOnHand * s.AverageCost), g.Max(s => s.AverageCost)));

        // D2: a per-base-unit anchor price per product — the base row's price, otherwise the smallest-factor priced
        // row's price divided by its factor. Used only as a hint; nothing is priced automatically.
        var anchorPerBase = units
            .Where(u => currentPrices.ContainsKey(u.Id) && u.ConversionFactorToBase > 0)
            .GroupBy(u => u.ProductId)
            .ToDictionary(g => g.Key, g =>
            {
                var anchor = g.OrderByDescending(u => u.IsBaseUnit).ThenBy(u => u.ConversionFactorToBase).ThenBy(u => u.SortOrder).First();
                return currentPrices[anchor.Id] / anchor.ConversionFactorToBase;
            });

        // R3a: the master MRP per unit (own, else derived from the nearest larger unit), compared with the tax-inclusive current price.
        var allUnits = (await db.ProductUnits.AsNoTracking().Where(u => productIds.Contains(u.ProductId) && u.IsActive).ToListAsync(ct))
            .GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => g.ToList());
        var settings = await db.BusinessSettings.AsNoTracking().FirstAsync(ct);
        var percents = settings.CountryId is { } countryId
            ? await taxResolver.ResolveCurrentSalesPercentsAsync(countryId, await TaxDates.TodayAsync(db, countryId, null, ct), productIds, ct)
            : new Dictionary<Guid, decimal>();

        var rows = units.Select(u =>
        {
            var avgCost = avgCosts.GetValueOrDefault(u.ProductId, 0m);
            var costPerUnit = avgCost * u.ConversionFactorToBase;
            var hasPrice = currentPrices.TryGetValue(u.Id, out var price);
            var margin = hasPrice && price > 0 ? Math.Round((price - costPerUnit) / price * 100, 2) : (decimal?)null;
            decimal? suggested = anchorPerBase.TryGetValue(u.ProductId, out var perBase)
                ? Math.Round(perBase * u.ConversionFactorToBase, 2, MidpointRounding.AwayFromZero)
                : null;

            var mrp = MrpResolver.Resolve(u, allUnits.GetValueOrDefault(u.ProductId) ?? [], null, null);
            var mrpValue = mrp?.Snapshot is > 0 ? mrp?.Snapshot : null;
            var inclusive = hasPrice ? (u.Product.PriceIncludesTax ?? settings.SellingPricesIncludeTax ? price : price * (1m + percents.GetValueOrDefault(u.ProductId, 0m) / 100m)) : (decimal?)null;
            var above = mrp is { } m && mrpValue is not null && inclusive is { } incl && incl > m.Exact(1m);

            return new PricingRowDto(
                u.ProductId, u.Product.Sku, u.Product.Name,
                u.Id, u.Unit.ShortCode, u.Label ?? u.Unit.Name,
                u.ConversionFactorToBase, u.Product.BaseUnit.ShortCode, u.SortOrder, u.IsBaseUnit,
                costPerUnit, hasPrice ? price : null, suggested, margin, SalesTaxLookup.Label(taxes, u.ProductId),
                mrpValue, mrpValue is not null && u.Mrp is null, above);
        }).ToList();

        return Ok(rows);
    }

    [HttpGet("{productUnitId:guid}/history")]
    public async Task<ActionResult<IReadOnlyList<SellingPriceHistoryDto>>> History(Guid productUnitId, CancellationToken ct)
    {
        var history = await db.SellingPrices
            .Where(p => p.ProductUnitId == productUnitId)
            .OrderByDescending(p => p.EffectiveFrom)
            .Select(p => new SellingPriceHistoryDto(p.Id, p.Price, p.EffectiveFrom, p.EffectiveTo))
            .ToListAsync(ct);

        return Ok(history);
    }

    [HttpPut("{productUnitId:guid}")]
    public async Task<IActionResult> SetPrice(Guid productUnitId, SetPriceRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        try
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
            await pricingService.SetPriceAsync(productUnitId, request.Price, userId, ct);
            return NoContent();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
    }
}
