using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>R3c: how a bill-level purchase charge is spread over the purchase lines. Stored as its name (varchar(16)) with a CHECK. Weight is deferred (R3c-Q6).</summary>
public enum AllocationBasis
{
    /// <summary>By line value (gross minus line discount). The default and today's behaviour.</summary>
    Value,
    /// <summary>By the line's base quantity.</summary>
    Quantity,
}

/// <summary>
/// R3c: a company's catalogue of bill-level purchase charge types (table <c>PurchaseChargeTypes</c>). Seeded with
/// Freight, LoadingUnloading, Packing and Other per company; <c>Other</c> is a system type and cannot be deactivated.
/// Unique on (CompanyId, Code); alternate key (CompanyId, Id) for the same-company FK from <see cref="PurchaseCharge"/>.
/// </summary>
public class PurchaseChargeType : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>Stable code, varchar(32), e.g. <c>Freight</c>, <c>LoadingUnloading</c>, <c>Packing</c>, <c>Other</c>; unique per company.</summary>
    public required string Code { get; set; }

    /// <summary>Display name, varchar(60).</summary>
    public required string Name { get; set; }

    /// <summary>System types (<c>Other</c>) cannot be deactivated or renamed away.</summary>
    public bool IsSystem { get; set; }
    public bool IsActive { get; set; } = true;
    public short SortOrder { get; set; }
}

/// <summary>
/// R3c: one typed bill-level charge of a purchase. Either entered when the purchase is created
/// (<see cref="CostAdjustmentId"/> NULL; its line allocations add up to the lines' <c>BillChargeShare</c>, so tax and totals are unchanged)
/// or added later through a <see cref="PurchaseCostAdjustment"/>. Amounts are in the company base currency, numeric(18,4).
/// </summary>
public class PurchaseCharge : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    /// <summary>Same-company composite FK (CompanyId, PurchaseOrderId) -> PurchaseOrders. Cascade.</summary>
    public Guid PurchaseOrderId { get; set; }

    /// <summary>NULL = entered at purchase create. Set = belongs to that late landed-cost document (composite FK, Restrict).</summary>
    public Guid? CostAdjustmentId { get; set; }
    public PurchaseCostAdjustment? CostAdjustment { get; set; }

    /// <summary>Same-company composite FK (CompanyId, ChargeTypeId) -> PurchaseChargeTypes. Restrict.</summary>
    public Guid ChargeTypeId { get; set; }

    /// <summary>The type's name when the charge was entered (snapshot; history is never recomputed).</summary>
    public required string ChargeTypeName { get; set; }

    /// <summary>Base-currency amount. Never negative, except on a charge that belongs to a reversal document (<see cref="CostAdjustmentId"/> set).</summary>
    public decimal Amount { get; set; }

    /// <summary>The amount in the document currency, where it differs from the base currency.</summary>
    public decimal? OriginalAmount { get; set; }

    public AllocationBasis AllocationBasis { get; set; } = AllocationBasis.Value;

    /// <summary>The supplier's bill the charge came from (free text, varchar(60)).</summary>
    public string? SupplierBillRef { get; set; }

    public short SortOrder { get; set; }

    public List<PurchaseChargeAllocation> Allocations { get; set; } = [];
}

/// <summary>R3c: the share of one <see cref="PurchaseCharge"/> that lands on one purchase line. Unique on (charge, line). No CompanyId: it reaches the company through its charge.</summary>
public class PurchaseChargeAllocation
{
    public Guid Id { get; set; }

    public Guid PurchaseChargeId { get; set; }
    public PurchaseCharge PurchaseCharge { get; set; } = null!;

    /// <summary>Restrict: a line that carries landed cost cannot be deleted.</summary>
    public Guid PurchaseOrderLineId { get; set; }

    /// <summary>Base-currency share, numeric(18,4). Signed like its charge.</summary>
    public decimal Amount { get; set; }

    public decimal? OriginalAmount { get; set; }
}
