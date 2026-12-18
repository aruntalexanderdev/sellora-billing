using Sellora.Domain.Entities;

namespace Sellora.Domain.Pricing;

/// <summary>R3c: a markup rule as submitted. The key is (CategoryId, SubcategoryId, PriceLevel); null level = all levels.</summary>
public sealed record MarkupRuleInput(
    Guid CategoryId, Guid? SubcategoryId, PriceLevel? PriceLevel, decimal MarkupPercent,
    MarkupRoundingMode RoundingMode = MarkupRoundingMode.None, RoundingDirection RoundingDirection = RoundingDirection.Nearest);

/// <summary>R3c: which products a bulk run covers. <see cref="Uncategorised"/> selects products without a category (explicit % methods only).</summary>
public sealed record BulkFilters(
    Guid? CategoryId = null, Guid? SubcategoryId = null, bool Uncategorised = false, Guid? SupplierId = null, string? Search = null, IReadOnlyList<Guid>? ProductIds = null);

/// <summary>R3c: a bulk run request. <see cref="BranchId"/> null = the company price of <see cref="Level"/>.</summary>
public sealed record BulkPreviewInput(
    PriceLevel Level, Guid? BranchId, PriceChangeMethod Method, decimal? Percent, MarkupRoundingMode? RoundingMode, RoundingDirection? RoundingDirection,
    BulkFilters Filters, string? Reason);
