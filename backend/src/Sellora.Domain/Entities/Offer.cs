using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>R5a: what an offer gives. Stored as its name; the CHECKs on offers and on the invoice snapshots list the names.</summary>
public enum OfferKind
{
    /// <summary>Percent off the matching lines.</summary>
    LinePercent,
    /// <summary>A flat amount off each sold unit of one product unit (never converted to another unit, BR3).</summary>
    LineAmount,
    /// <summary>Percent off a bill that reaches the minimum.</summary>
    BillPercent,
    /// <summary>A flat amount off a bill that reaches the minimum.</summary>
    BillAmount,
}

/// <summary>R5a: the stored states (BR8). Scheduled, Active and Expired are derived from the clock and never stored.</summary>
public enum OfferStatus
{
    Draft,
    /// <summary>A branch offer waiting for the company's decision.</summary>
    Pending,
    Approved,
    Rejected,
    Paused,
    Ended,
}

public enum OfferTargetType { Product, Category, Subcategory }

/// <summary>
/// R5a: a discount the server applies at billing by itself. A company offer (<see cref="BranchId"/> null) applies to all or chosen branches; a branch offer
/// applies to its own branch only, once the company approved it. An invoice snapshots what it used, so editing an offer never changes history (BR23).
/// </summary>
public class Offer : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>The branch that owns the offer; NULL = a company offer. Set by the server, never taken from a client body (BR7).</summary>
    public Guid? BranchId { get; set; }

    /// <summary>Company offers only: true = every branch, false = the branches in <see cref="Branches"/>.</summary>
    public bool AllBranches { get; set; }

    /// <summary>Printed on the bill.</summary>
    public required string Name { get; set; }

    /// <summary>Internal note, never printed.</summary>
    public string? Description { get; set; }

    public OfferKind Kind { get; set; }

    /// <summary>A percent (0 to 100) or an amount in the base currency, by <see cref="Kind"/>.</summary>
    public decimal Value { get; set; }

    /// <summary>Percent kinds only: the most the offer gives on one line or bill.</summary>
    public decimal? MaxDiscount { get; set; }

    /// <summary>Bill kinds only (required): the bill, tax included, must reach this amount (BR4).</summary>
    public decimal? MinBillAmount { get; set; }

    /// <summary>Wall-clock time at the selling branch (BR5), not UTC. Start is inclusive, end is exclusive.</summary>
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }

    /// <summary>Bit mask: 1 = Monday, 2 = Tuesday, 4 = Wednesday ... 64 = Sunday; 127 = every day.</summary>
    public short Weekdays { get; set; } = 127;

    /// <summary>Optional daily window. An end before the start crosses midnight and belongs to the weekday it started on.</summary>
    public TimeOnly? WindowStart { get; set; }
    public TimeOnly? WindowEnd { get; set; }

    /// <summary>R5a-D5: the offer is not reduced to stop at cost. Company offers only.</summary>
    public bool AllowBelowCost { get; set; }

    public OfferStatus Status { get; set; } = OfferStatus.Draft;

    /// <summary>BR10: the company paused it, so only the company can resume it.</summary>
    public bool PausedByCompany { get; set; }

    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? SubmittedByUserId { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public string? RejectionReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid UpdatedByUserId { get; set; }

    /// <summary>PostgreSQL xmin: a stale edit is refused.</summary>
    public uint Version { get; set; }

    public ICollection<OfferTarget> Targets { get; set; } = new List<OfferTarget>();
    public ICollection<OfferBranch> Branches { get; set; } = new List<OfferBranch>();
    public ICollection<OfferPriceLevel> PriceLevels { get; set; } = new List<OfferPriceLevel>();
}

/// <summary>What a line offer applies to. Exactly the ids of its <see cref="TargetType"/> are set.</summary>
public class OfferTarget
{
    public Guid Id { get; set; }
    public Guid OfferId { get; set; }
    public Offer Offer { get; set; } = null!;

    public OfferTargetType TargetType { get; set; }

    public Guid? ProductId { get; set; }

    /// <summary>Only with a product. NULL = every unit of the product (percent offers only; the service requires it for a flat amount).</summary>
    public Guid? ProductUnitId { get; set; }

    public Guid? CategoryId { get; set; }
    public Guid? SubcategoryId { get; set; }
}

/// <summary>A branch a company offer applies to when it does not apply to all of them.</summary>
public class OfferBranch
{
    public Guid OfferId { get; set; }
    public Offer Offer { get; set; } = null!;
    public Guid BranchId { get; set; }
}

/// <summary>A price level of the bill the offer applies to (BR26).</summary>
public class OfferPriceLevel
{
    public Guid OfferId { get; set; }
    public Offer Offer { get; set; } = null!;
    public PriceLevel PriceLevel { get; set; }
}
