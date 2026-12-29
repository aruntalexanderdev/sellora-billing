using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;
using Sellora.Domain.Offers;

namespace Sellora.Api.Contracts;

public record OfferTargetRequest([Required] OfferTargetType? TargetType, Guid? ProductId = null, Guid? ProductUnitId = null, Guid? CategoryId = null, Guid? SubcategoryId = null);

/// <summary>Times are local to the branch, without a time zone ("2026-12-28T17:30"). <see cref="Weekdays"/>: 1 = Monday ... 64 = Sunday, added up. Branch users' <see cref="AllBranches"/> and
/// <see cref="BranchIds"/> are ignored: their offer is for their own branch.</summary>
public record SaveOfferRequest(
    [Required, MaxLength(80)] string? Name,
    [Required] OfferKind? Kind,
    [Range(0, 999999999)] decimal Value,
    [Required] DateTime? StartsAt,
    [Required] DateTime? EndsAt,
    [MaxLength(500)] OfferTargetRequest[]? Targets = null,
    [MaxLength(300)] string? Description = null,
    [Range(0, 999999999)] decimal? MaxDiscount = null,
    [Range(0, 999999999)] decimal? MinBillAmount = null,
    [Range(1, 127)] short Weekdays = 127,
    TimeOnly? WindowStart = null,
    TimeOnly? WindowEnd = null,
    PriceLevel[]? PriceLevels = null,
    bool AllBranches = false,
    Guid[]? BranchIds = null,
    bool AllowBelowCost = false,
    // Required on an edit: the version the caller read. A newer one answers 409.
    uint? Version = null);

public record OfferVersionRequest([Required] uint? Version);

public record RejectOfferRequest([Required] uint? Version, [MaxLength(200)] string? Reason);

public record OfferTargetDto(OfferTargetType TargetType, Guid? ProductId, Guid? ProductUnitId, Guid? CategoryId, Guid? SubcategoryId, string Name, string? UnitName, int? ProductCount = null);

/// <summary>A category or subcategory offered by the item picker, with the number of active products in it (new ones join by themselves).</summary>
public record OfferPickerCategoryDto(OfferTargetType TargetType, Guid Id, string Name, int ProductCount);

/// <summary><see cref="ProductUnitId"/> is set only when picking by unit (a flat amount needs one).</summary>
public record OfferPickerProductDto(Guid ProductId, Guid? ProductUnitId, string Name, string? UnitName, string Sku, string? CategoryName, string? Barcode);

/// <summary><see cref="Exact"/> = the search was a barcode: the picker adds that product at once.</summary>
public record OfferPickerDto(IReadOnlyList<OfferPickerCategoryDto> Categories, IReadOnlyList<OfferPickerProductDto> Products, bool HasMore, bool Exact);

public record OfferBranchDto(Guid Id, string Code, string Name);

/// <summary><see cref="Branch"/> null = a company offer. <see cref="Status"/> is what the user sees (Scheduled, Active and Expired follow the clock).</summary>
public record OfferListItemDto(
    Guid Id, string Name, OfferKind Kind, decimal Value, decimal? MaxDiscount, decimal? MinBillAmount, OfferDisplayStatus Status, OfferBranchDto? Branch, bool AllBranches,
    IReadOnlyList<OfferBranchDto> Branches, IReadOnlyList<OfferTargetDto> Targets, DateTime StartsAt, DateTime EndsAt, short Weekdays, TimeOnly? WindowStart, TimeOnly? WindowEnd,
    IReadOnlyList<PriceLevel> PriceLevels, IReadOnlyList<OfferAction> Actions, uint Version);

public record OfferHistoryDto(DateTimeOffset At, string Action, string UserName, string? Reason);

/// <summary><see cref="History"/> is empty for a branch user reading a company offer.</summary>
public record OfferDetailDto(
    OfferListItemDto Offer, string? Description, bool AllowBelowCost, bool PausedByCompany, string? RejectionReason, IReadOnlyList<OfferHistoryDto> History);

public record OfferListDto(IReadOnlyList<OfferListItemDto> Items, int Total, int Page, int PageSize, IReadOnlyDictionary<string, int> Counts);
