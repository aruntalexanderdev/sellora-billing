using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

/// <summary>One pricing-grid row per active, sellable product unit. <c>SuggestedPrice</c> scales the base price (or,
/// without one, the smallest-factor priced unit's per-base price) by this unit's factor; null when nothing is priced.</summary>
public record PricingRowDto(
    Guid ProductId, string ProductSku, string ProductName,
    Guid ProductUnitId, string UnitCode, string UnitLabel,
    decimal ConversionFactorToBase, string BaseUnitLabel, short SortOrder, bool IsBaseUnit,
    decimal CostPerUnit, decimal? CurrentPrice, decimal? SuggestedPrice, decimal? MarginPercent, string TaxLabel,
    // R3a: the unit's MRP (its own, else the nearest larger unit's converted per unit: MrpIsDerived). AboveMrp: the tax-inclusive current price exceeds it (a warning only).
    decimal? Mrp = null, bool MrpIsDerived = false, bool AboveMrp = false,
    // ---- R3b: the level and branch the row is shown for (BranchId null = the company view). CurrentPrice is that scope and level's OWN open row; CompanyPrice the company row
    // of the same level; Effective* what the till charges at that branch (first match of branch+level, company+level, branch Retail, company Retail). MarginPercent and
    // AboveMrp are evaluated on the effective price.
    PriceLevel Level = PriceLevel.Retail, Guid? BranchId = null, decimal? CompanyPrice = null,
    decimal? EffectivePrice = null, PriceLevel? EffectiveLevel = null, PriceScope? EffectiveScope = null,
    // ---- R3c: the newest landed cost per this unit (company-wide, tax-exclusive; null = no cost), and the markup rule's suggestion for the row's level (rules only suggest, BR8).
    // RuleCappedAtMrp: the suggestion was cut to the MRP; RuleBelowCost: it is below the landed cost. Per-unit cess is ignored in a tax-inclusive suggestion (DQ9).
    decimal? LatestCostPerUnit = null, decimal? RulePrice = null, Guid? RuleId = null, bool RuleCappedAtMrp = false, bool RuleBelowCost = false
);

public record SellingPriceHistoryDto(
    Guid Id, decimal Price, DateTimeOffset EffectiveFrom, DateTimeOffset? EffectiveTo,
    // ---- R3b: which level and branch (null = company) the row is for, and who set it.
    PriceLevel Level = PriceLevel.Retail, Guid? BranchId = null, string? BranchName = null, string CreatedByName = "");

/// <summary>R3b: a price level and its display name (seeded per company).</summary>
public record PriceLevelDto(PriceLevel Code, string Name, short SortOrder);

/// <summary>R3b: <see cref="BranchId"/> null = the company price; set = a price for that branch only.</summary>
public record SetPriceRequest(
    [Range(0, double.MaxValue)] decimal Price,
    PriceLevel Level = PriceLevel.Retail,
    Guid? BranchId = null,
    // R3c-DQ8: Manual (default) or Rule (the client applied a rule's suggestion); Bulk is refused (400 on source).
    PriceChangeSource? Source = null
);

/// <summary>R3b: one branch's reorder level of a product. <see cref="ReorderLevel"/> null = inherits the product level; <see cref="EffectiveReorderLevel"/> is what the alerts use
/// (0 = no alert). <see cref="CanEdit"/>: the caller holds Inventory.Edit at that branch.</summary>
public record ProductBranchSettingDto(Guid BranchId, string BranchCode, string BranchName, decimal? ReorderLevel, decimal EffectiveReorderLevel, bool CanEdit);

public record SetProductBranchSettingRequest([Range(typeof(decimal), "-999999999999999", "999999999999999")] decimal? ReorderLevel);
