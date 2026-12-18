using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>R3c: lifecycle of a saved bulk price run.</summary>
public enum PriceChangeBatchStatus
{
    /// <summary>Saved preview; no price written.</summary>
    Previewed,
    /// <summary>Apply is running or was interrupted; calling apply again resumes the Pending lines.</summary>
    Applying,
    Applied,
    /// <summary>The preview timed out (ExpiresAt) before it was applied.</summary>
    Expired,
}

/// <summary>R3c: how a bulk run derives the new price (BR11).</summary>
public enum PriceChangeMethod
{
    /// <summary>Cost basis x (1 + percent).</summary>
    OverCost,
    /// <summary>MRP x (1 - percent); only for units with an MRP.</summary>
    BelowMrp,
    /// <summary>Current price x (1 + percent); negative lowers.</summary>
    AdjustPercent,
    /// <summary>The matching markup rule.</summary>
    MarkupRule,
}

/// <summary>R3c: outcome of one line of a bulk run.</summary>
public enum PriceChangeLineStatus
{
    Pending,
    /// <summary>The new price equals the current one.</summary>
    Unchanged,
    /// <summary>Not written: no cost, no MRP, price at or below 0, no current price, MRP dropped, or below cost without acknowledgement.</summary>
    Skipped,
    Applied,
    /// <summary>The current price differs from the previewed old price; not written.</summary>
    Stale,
    Failed,
}

/// <summary>R3c: where a <see cref="SellingPrice"/> row came from. NULL on a row = a manual price from before R3c.</summary>
public enum PriceChangeSource
{
    Manual,
    Bulk,
    /// <summary>A single price the client labelled as taken from a markup-rule suggestion (R3c-DQ8).</summary>
    Rule,
}

/// <summary>
/// R3c: a bulk price run. The preview is saved so apply can detect rows changed since the preview, resume after a crash and keep the
/// run record (AC-26). Prices are not written at preview. Company-owned; <see cref="BranchId"/> NULL = the company price.
/// </summary>
public class PriceChangeBatch : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    public PriceChangeBatchStatus Status { get; set; } = PriceChangeBatchStatus.Previewed;
    public PriceChangeMethod Method { get; set; }

    /// <summary>The method's percent, numeric(9,4); NULL for MarkupRule.</summary>
    public decimal? Percent { get; set; }

    public MarkupRoundingMode? RoundingMode { get; set; }
    public RoundingDirection? RoundingDirection { get; set; }

    public PriceLevel PriceLevel { get; set; }

    /// <summary>NULL = company prices. Same-company composite FK (CompanyId, BranchId) -> Branches.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>The filters the run was previewed with (jsonb); apply re-evaluates them server-side.</summary>
    public string FiltersJson { get; set; } = "{}";

    /// <summary>Required, varchar(300).</summary>
    public required string Reason { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Preview validity (created + 30 min).</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }

    /// <summary>The user confirmed selling below cost for the flagged lines (AC-16).</summary>
    public bool AcknowledgedBelowCost { get; set; }

    public int TotalCount { get; set; }
    public int ChangedCount { get; set; }
    public int UnchangedCount { get; set; }
    public int SkippedCount { get; set; }
    public int AppliedCount { get; set; }
    public int StaleCount { get; set; }
    public int FailedCount { get; set; }

    public List<PriceChangeBatchLine> Lines { get; set; } = [];
}

/// <summary>R3c: one product unit of a <see cref="PriceChangeBatch"/>. Unique on (BatchId, ProductUnitId). No CompanyId: it reaches the company through its run.</summary>
public class PriceChangeBatchLine
{
    public Guid Id { get; set; }

    public Guid BatchId { get; set; }
    public PriceChangeBatch Batch { get; set; } = null!;

    public Guid ProductId { get; set; }
    public Guid ProductUnitId { get; set; }

    /// <summary>The price in the run's scope when previewed (numeric(18,4)); NULL = none. Apply compares it to detect stale rows.</summary>
    public decimal? OldPrice { get; set; }
    public decimal? NewPrice { get; set; }

    /// <summary>Cost per selling unit, numeric(18,6).</summary>
    public decimal? CostPerUnit { get; set; }
    public decimal? Mrp { get; set; }

    /// <summary>Margin on the tax-exclusive price, numeric(9,2).</summary>
    public decimal? MarginPercent { get; set; }

    public bool CappedAtMrp { get; set; }
    public bool BelowCost { get; set; }

    public PriceChangeLineStatus Status { get; set; } = PriceChangeLineStatus.Pending;

    /// <summary>Reason code for Skipped / Stale / Failed lines, varchar(40).</summary>
    public string? Reason { get; set; }

    /// <summary>The price row this line wrote (SetNull).</summary>
    public Guid? SellingPriceId { get; set; }
}
