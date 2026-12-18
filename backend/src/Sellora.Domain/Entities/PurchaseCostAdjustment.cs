using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>R3c: whether a landed-cost document adds charges or undoes an earlier one.</summary>
public enum PurchaseCostAdjustmentKind
{
    /// <summary>A late charge added to a received purchase.</summary>
    Charge,
    /// <summary>Takes a previous Charge document back; always has <c>ReversesAdjustmentId</c>.</summary>
    Reversal,
}

/// <summary>
/// R3c: a late landed-cost document (series <c>LCA</c>) on a purchase: a value ledger only. It re-costs the remaining stock of the
/// purchase's batches (<c>PurchaseBatch.UnitCost</c> is updated in place, explained by <see cref="Lines"/>); the share for stock already
/// sold or returned goes to <see cref="CostVariance"/>. No tax rows, no payable change, no StockMovement (R3c-DQ2, DQ3).
/// Its charges are <see cref="PurchaseCharge"/> rows with <c>CostAdjustmentId</c> set.
/// </summary>
public class PurchaseCostAdjustment : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, BranchId) -> Branches.</summary>
    public Guid BranchId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, PurchaseOrderId) -> PurchaseOrders. Restrict.</summary>
    public Guid PurchaseOrderId { get; set; }

    /// <summary>Document number from the <c>LCA</c> series; unique per company.</summary>
    public required string AdjustmentNo { get; set; }

    public PurchaseCostAdjustmentKind Kind { get; set; }

    /// <summary>Set exactly when <see cref="Kind"/> is Reversal. Unique: a document is reversed at most once. Same-company composite self-FK.</summary>
    public Guid? ReversesAdjustmentId { get; set; }

    public DateOnly AdjustmentDate { get; set; }

    /// <summary>Required, varchar(300).</summary>
    public required string Reason { get; set; }

    /// <summary>Signed, numeric(18,4). Always equals <see cref="CapitalisedAmount"/> + <see cref="VarianceAmount"/> (CHECK).</summary>
    public decimal TotalAmount { get; set; }

    /// <summary>The part that went into the cost of the remaining stock.</summary>
    public decimal CapitalisedAmount { get; set; }

    /// <summary>The part for stock already sold or returned, recorded in <see cref="CostVariance"/>.</summary>
    public decimal VarianceAmount { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Set on the original when a reversal document is posted.</summary>
    public DateTimeOffset? ReversedAt { get; set; }

    public List<PurchaseCostAdjustmentLine> Lines { get; set; } = [];
}

/// <summary>R3c: one row per batch and location touched by a <see cref="PurchaseCostAdjustment"/>. No CompanyId: it reaches the company through its adjustment.</summary>
public class PurchaseCostAdjustmentLine
{
    public Guid Id { get; set; }

    public Guid AdjustmentId { get; set; }
    public PurchaseCostAdjustment Adjustment { get; set; } = null!;

    public Guid PurchaseOrderLineId { get; set; }
    public Guid PurchaseBatchId { get; set; }
    public Guid ProductId { get; set; }

    /// <summary>The location whose stock was re-costed; NULL = the batch's already sold or returned remainder (carries <see cref="AllocatedAmount"/>).</summary>
    public Guid? StockLocationId { get; set; }

    /// <summary>The charge share allocated to the batch (set on the NULL-location row), numeric(18,4).</summary>
    public decimal? AllocatedAmount { get; set; }

    /// <summary>Base units the row covers, numeric(18,3).</summary>
    public decimal BaseQty { get; set; }

    /// <summary>Per-base-unit cost, numeric(18,6).</summary>
    public decimal UnitCostBefore { get; set; }
    public decimal UnitCostAfter { get; set; }

    /// <summary>The value this row added to stock, numeric(18,4).</summary>
    public decimal ValueChange { get; set; }
}

/// <summary>R3c: what kind of event produced a <see cref="CostVariance"/> entry.</summary>
public enum CostVarianceSourceType
{
    LandedCost,
    LandedCostReversal,
    PurchaseReturn,
    SalesReturn,
    /// <summary>A cancelled sale whose units go back at a batch cost that a landed-cost adjustment moved after the sale.</summary>
    SaleCancellation,
}

/// <summary>
/// R3c: an append-only, signed cost variance: landed cost for stock that was already sold, and cost differences on returns after a re-cost.
/// Sold COGS is never changed (R3c-Q8, D9); the variance is reported next to it.
/// </summary>
public class CostVariance : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, BranchId) -> Branches.</summary>
    public Guid BranchId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, ProductId) -> Products.</summary>
    public Guid ProductId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, PurchaseBatchId) -> PurchaseBatches.</summary>
    public Guid PurchaseBatchId { get; set; }

    public CostVarianceSourceType SourceType { get; set; }

    /// <summary>Id and number of the source document (adjustment or return). No FK: the source is in different tables per <see cref="SourceType"/>.</summary>
    public Guid SourceId { get; set; }
    public required string SourceNo { get; set; }

    /// <summary>numeric(18,3).</summary>
    public decimal BaseQty { get; set; }

    /// <summary>Signed, numeric(18,4).</summary>
    public decimal Amount { get; set; }

    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid UserId { get; set; }
}
