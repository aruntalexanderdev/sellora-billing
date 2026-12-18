using Sellora.Domain.Entities;

namespace Sellora.Domain.Purchasing;

/// <summary>R3c: one late charge, in the base currency.</summary>
public sealed record CostAdjustmentChargeInput(Guid ChargeTypeId, decimal Amount, AllocationBasis AllocationBasis = AllocationBasis.Value, string? SupplierBillRef = null);

/// <summary>R3c: a late landed-cost document request. Date and reason are required to post, not to preview.</summary>
public sealed record CostAdjustmentInput(DateOnly? AdjustmentDate, string? Reason, IReadOnlyList<CostAdjustmentChargeInput> Charges, string? IdempotencyKey = null);

/// <summary>R3c: what a late charge does to one batch. <see cref="Increment"/> is per base unit; <see cref="Capitalised"/> goes into stock value, <see cref="Variance"/> into cost variance.</summary>
public sealed record CostAdjustmentPreviewLine(
    Guid PurchaseOrderLineId, Guid ProductId, string ProductName, Guid PurchaseBatchId, string? InternalBatchNo,
    decimal Allocated, decimal PurchasedBaseQty, decimal RemainingBaseQty, decimal UnitCostBefore, decimal Increment, decimal Capitalised, decimal Variance);

public sealed record CostAdjustmentPreview(decimal Total, decimal Capitalised, decimal Variance, IReadOnlyList<CostAdjustmentPreviewLine> Lines);
