using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Controllers;

[ApiController]
[Route("api/v1/pricing")]
[Authorize(Policy = "Inventory.Price")]
public class PricingController(SelloraDbContext db, IPricingService pricingService, IEffectivePermissionService effectivePermissions, ITaxResolver taxResolver) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PricingRowDto>>> List([FromQuery] string? search, CancellationToken ct = default,
        [FromQuery] PriceLevel level = PriceLevel.Retail, [FromQuery] Guid? branchId = null)
    {
        if (!Enum.IsDefined(level)) return BadField("level", "Select a valid price level.");
        if (branchId is { } branch)
        {
            // R3b-OQ5: an unknown, foreign or inaccessible branch is a 400 on branchId (reads may look at an inactive one); an accessible one needs Inventory.Price there.
            try { await BranchRules.EnsureCanUseAsync(db, branch, requireActive: false, "branchId", ct); }
            catch (DomainValidationException ex) { return BadField(ex.Field, ex.Message); }
            if (!(await effectivePermissions.GetCurrentAsync(ct)).HasAtBranch("Inventory.Price", branch)) return Problem(statusCode: 403, title: "You are not allowed to see prices for this branch.");
        }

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

        // R3b: several rows are open per unit (levels, branch). Own = this scope's row at this level; the company row of the level; and the effective price (what the till charges).
        var openRows = await PriceResolver.LoadOpenAsync(db, unitIds, branchId, ct);
        var ownPrices = openRows.ToDictionary(kv => kv.Key, kv => kv.Value.Where(r => r.Level == level && r.BranchId == branchId).Select(r => (decimal?)r.Price).FirstOrDefault())
            .Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!.Value);
        var companyPrices = openRows.ToDictionary(kv => kv.Key, kv => kv.Value.Where(r => r.Level == level && r.BranchId == null).Select(r => (decimal?)r.Price).FirstOrDefault())
            .Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!.Value);
        var currentPrices = openRows
            .Select(kv => (Unit: kv.Key, Resolved: PriceResolver.Resolve(kv.Value, level, branchId)))
            .Where(x => x.Resolved is not null)
            .ToDictionary(x => x.Unit, x => x.Resolved!.Value);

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
                return currentPrices[anchor.Id].Price / anchor.ConversionFactorToBase;
            });

        // R3a: the master MRP per unit (own, else derived from the nearest larger unit), compared with the tax-inclusive current price.
        var allUnits = (await db.ProductUnits.AsNoTracking().Where(u => productIds.Contains(u.ProductId) && u.IsActive).ToListAsync(ct))
            .GroupBy(u => u.ProductId).ToDictionary(g => g.Key, g => g.ToList());
        var settings = await db.BusinessSettings.AsNoTracking().FirstAsync(ct);
        var percents = settings.CountryId is { } countryId
            ? await taxResolver.ResolveCurrentSalesPercentsAsync(countryId, await TaxDates.TodayAsync(db, countryId, null, ct), productIds, ct)
            : new Dictionary<Guid, decimal>();

        // R3c: the newest landed cost and the active markup rules (a rule only suggests; nothing is applied here).
        var marginCtx = await MarginPricingContext.LoadAsync(db, taxResolver, productIds, ct);
        var rules = await db.MarkupRules.AsNoTracking().Where(r => r.IsActive).ToListAsync(ct);

        var rows = units.Select(u =>
        {
            var avgCost = avgCosts.GetValueOrDefault(u.ProductId, 0m);
            var costPerUnit = avgCost * u.ConversionFactorToBase;
            var hasPrice = currentPrices.TryGetValue(u.Id, out var effective);
            var price = effective.Price;
            var margin = hasPrice && price > 0 ? Math.Round((price - costPerUnit) / price * 100, 2) : (decimal?)null;
            decimal? suggested = anchorPerBase.TryGetValue(u.ProductId, out var perBase)
                ? Math.Round(perBase * u.ConversionFactorToBase, 2, MidpointRounding.AwayFromZero)
                : null;

            var mrp = MrpResolver.Resolve(u, allUnits.GetValueOrDefault(u.ProductId) ?? [], null, null);
            var mrpValue = mrp?.Snapshot is > 0 ? mrp?.Snapshot : null;
            var inclusive = hasPrice ? (u.Product.PriceIncludesTax ?? settings.SellingPricesIncludeTax ? price : price * (1m + percents.GetValueOrDefault(u.ProductId, 0m) / 100m)) : (decimal?)null;
            var above = mrp is { } m && mrpValue is not null && inclusive is { } incl && incl > m.Exact(1m);

            var latestCost = marginCtx.CostPerBase(u.ProductId) is { } perBase2 ? StockCost.PerBaseUnit(perBase2 * u.ConversionFactorToBase) : (decimal?)null;
            var rule = MarkupCalculator.PickRule(rules, u.Product.CategoryId, u.Product.SubcategoryId, level);
            var suggestion = rule is null ? null
                : MarkupCalculator.Compute(marginCtx.Input(u.Product, u, PriceChangeMethod.MarkupRule, rule.MarkupPercent, rule.RoundingMode, rule.RoundingDirection, null));

            return new PricingRowDto(
                u.ProductId, u.Product.Sku, u.Product.Name,
                u.Id, u.Unit.ShortCode, u.Label ?? u.Unit.Name,
                u.ConversionFactorToBase, u.Product.BaseUnit.ShortCode, u.SortOrder, u.IsBaseUnit,
                costPerUnit, ownPrices.TryGetValue(u.Id, out var own) ? own : null, suggested, margin, SalesTaxLookup.Label(taxes, u.ProductId),
                mrpValue, mrpValue is not null && u.Mrp is null, above,
                level, branchId, companyPrices.TryGetValue(u.Id, out var companyPrice) ? companyPrice : null,
                hasPrice ? effective.Price : null, hasPrice ? effective.LevelUsed : null, hasPrice ? effective.Scope : null,
                latestCost, suggestion?.Price, rule?.Id, suggestion?.CappedAtMrp ?? false, suggestion?.BelowCost ?? false);
        }).ToList();

        return Ok(rows);
    }

    /// <summary>Price history. <c>branchId</c> = that branch's rows; without it the company rows, or with <c>all=true</c> every scope the caller may see. <c>level</c> filters one level.</summary>
    [HttpGet("{productUnitId:guid}/history")]
    public async Task<ActionResult<IReadOnlyList<SellingPriceHistoryDto>>> History(Guid productUnitId, CancellationToken ct = default, [FromQuery] PriceLevel? level = null, [FromQuery] Guid? branchId = null,
        [FromQuery] bool all = false)
    {
        if (level is { } l && !Enum.IsDefined(l)) return BadField("level", "Select a valid price level.");
        if (branchId is { } branch)
        {
            try { await BranchRules.EnsureCanUseAsync(db, branch, requireActive: false, "branchId", ct); }
            catch (DomainValidationException ex) { return BadField(ex.Field, ex.Message); }
            if (!(await effectivePermissions.GetCurrentAsync(ct)).HasAtBranch("Inventory.Price", branch)) return Problem(statusCode: 403, title: "You are not allowed to see prices for this branch.");
        }

        var query = db.SellingPrices.AsNoTracking().Where(p => p.ProductUnitId == productUnitId);
        if (level is { } wanted) query = query.Where(p => p.PriceLevel == wanted);
        if (branchId is { } only) query = query.Where(p => p.BranchId == only);
        else if (!all) query = query.Where(p => p.BranchId == null);
        else
        {
            // Every scope the caller may see: company rows plus the branches they can use and hold Inventory.Price at.
            var set = await effectivePermissions.GetCurrentAsync(ct);
            var visible = set.PermittedBranches("Inventory.Price");
            var allowed = db.BranchContext.AllowedBranchIds;
            var ids = (visible is null ? allowed : allowed is null ? visible : visible.Intersect(allowed).ToHashSet())?.ToList();
            query = ids is null ? query : query.Where(p => p.BranchId == null || ids.Contains(p.BranchId.Value));
        }

        var rows = await query.OrderByDescending(p => p.EffectiveFrom)
            .Select(p => new { p.Id, p.Price, p.EffectiveFrom, p.EffectiveTo, p.PriceLevel, p.BranchId, CreatedBy = p.CreatedByUser.FirstName + " " + p.CreatedByUser.LastName })
            .ToListAsync(ct);
        var branchIds = rows.Where(r => r.BranchId != null).Select(r => r.BranchId!.Value).Distinct().ToList();
        var names = branchIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);

        return Ok(rows.Select(r => new SellingPriceHistoryDto(
            r.Id, r.Price, r.EffectiveFrom, r.EffectiveTo, r.PriceLevel, r.BranchId,
            r.BranchId is { } b ? names.GetValueOrDefault(b) : null, r.CreatedBy)).ToList());
    }

    /// <summary>Sets a price for (unit, level, branch). A company price (no branchId) needs company-level Inventory.Price (R3b-DQ1); a branch price needs it at that branch.</summary>
    [HttpPut("{productUnitId:guid}")]
    public async Task<IActionResult> SetPrice(Guid productUnitId, SetPriceRequest request, CancellationToken ct)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!Enum.IsDefined(request.Level)) return BadField("level", "Select a valid price level.");

        try
        {
            if (await CheckWriteScopeAsync(request.BranchId, ct) is { } denied) return denied;
            await pricingService.SetPriceAsync(productUnitId, request.Price, request.Level, request.BranchId, request.Source ?? PriceChangeSource.Manual, CurrentUserId(), ct);
            return NoContent();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        catch (PriceAccessForbiddenException ex)
        {
            return Problem(statusCode: 403, title: ex.Message);
        }
    }

    /// <summary>Removes a branch price or a company Wholesale/Special price (the open row is closed). The company Retail price cannot be removed. Idempotent.</summary>
    [HttpDelete("{productUnitId:guid}")]
    public async Task<IActionResult> ClearPrice(Guid productUnitId, CancellationToken ct = default, [FromQuery] PriceLevel? level = null, [FromQuery] Guid? branchId = null)
    {
        if (level is not { } l || !Enum.IsDefined(l)) return BadField("level", "Select a valid price level.");

        try
        {
            if (await CheckWriteScopeAsync(branchId, ct) is { } denied) return denied;
            await pricingService.ClearPriceAsync(productUnitId, l, branchId, CurrentUserId(), ct);
            return NoContent();
        }
        catch (DomainValidationException ex)
        {
            ModelState.AddModelError(ex.Field, ex.Message);
            return ValidationProblem(ModelState);
        }
        catch (PriceAccessForbiddenException ex)
        {
            return Problem(statusCode: 403, title: ex.Message);
        }
    }

    // 400 on branchId for an unknown, foreign, inaccessible or inactive branch (thrown by BranchRules); 403 when the branch is usable but Inventory.Price is not held there
    // (or, for a company price, not company-wide). The service repeats both checks.
    private async Task<IActionResult?> CheckWriteScopeAsync(Guid? branchId, CancellationToken ct)
    {
        if (branchId is { } branch) await BranchRules.EnsureCanUseAsync(db, branch, requireActive: true, "branchId", ct);
        var set = await effectivePermissions.GetCurrentAsync(ct);
        // DQ1: a company price needs Inventory.Price company-wide AND membership in every branch (a user limited to some branches cannot move prices the others use).
        var allowed = branchId is { } b ? set.HasAtBranch("Inventory.Price", b) : set.HasCompanyLevel("Inventory.Price") && db.BranchContext.AllowedBranchIds is null;
        return allowed ? null : Problem(statusCode: 403, title: branchId is null
            ? "You need company-wide price access to change company prices."
            : "You are not allowed to change prices for this branch.");
    }

    private ActionResult BadField(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return ValidationProblem(ModelState);
    }

    private Guid CurrentUserId() => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub")!);
}
