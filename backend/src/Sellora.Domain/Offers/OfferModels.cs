using Sellora.Domain.Entities;

namespace Sellora.Domain.Offers;

public sealed record OfferTargetInput(OfferTargetType TargetType, Guid? ProductId = null, Guid? ProductUnitId = null, Guid? CategoryId = null, Guid? SubcategoryId = null);

/// <summary>The terms of an offer (R5a). <see cref="AllBranches"/> and <see cref="BranchIds"/> count for company offers only: a branch offer is always for its own branch, which the server sets.</summary>
public sealed record OfferInput(
    string Name, OfferKind Kind, decimal Value, DateTime StartsAt, DateTime EndsAt,
    IReadOnlyList<OfferTargetInput> Targets,
    string? Description = null, decimal? MaxDiscount = null, decimal? MinBillAmount = null,
    short Weekdays = 127, TimeOnly? WindowStart = null, TimeOnly? WindowEnd = null,
    IReadOnlyList<PriceLevel>? PriceLevels = null,
    bool AllBranches = false, IReadOnlyList<Guid>? BranchIds = null, bool AllowBelowCost = false);

/// <summary>What a user sees: the stored status, with Approved split by the clock (BR8).</summary>
public enum OfferDisplayStatus { Draft, Pending, Scheduled, Active, Expired, Rejected, Paused, Ended }

/// <summary>What the caller may do with an offer now. The screens show exactly these buttons; every command checks again.</summary>
public enum OfferAction { Edit, Submit, Approve, Reject, Pause, Resume, End, Delete }

public sealed record OfferQuery(OfferDisplayStatus? Status = null, Guid? BranchId = null, OfferKind? Kind = null, string? Search = null, int Page = 1, int PageSize = 20);

public sealed record OfferView(Offer Offer, OfferDisplayStatus Status, IReadOnlyList<OfferAction> Actions);

/// <summary><see cref="Counts"/> ignores the status filter, so the tabs keep their numbers.</summary>
public sealed record OfferPage(IReadOnlyList<OfferView> Items, int Total, IReadOnlyDictionary<OfferDisplayStatus, int> Counts);

/// <summary>The caller can see the offer but may not change it (403).</summary>
public sealed class OfferForbiddenException(string message) : Exception(message);
