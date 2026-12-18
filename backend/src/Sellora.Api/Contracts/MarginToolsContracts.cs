using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

// R3c margin tools (docs/features/r3c-margin-tools.md, "API contract").

// ---- typed purchase charges

/// <summary>A bill charge of a purchase (or of a late landed-cost document), in the document currency (late charges: base currency).</summary>
public record PurchaseChargeRequest(
    [Required] Guid? ChargeTypeId,
    decimal Amount,
    AllocationBasis AllocationBasis = AllocationBasis.Value,
    [MaxLength(60)] string? SupplierBillRef = null);

public record PurchaseChargeAllocationDto(Guid PurchaseOrderLineId, decimal Amount, decimal? OriginalAmount);

/// <summary><see cref="Amount"/> is in the base currency (negative on a reversal document); <see cref="OriginalAmount"/> in the purchase currency (null on late charges).</summary>
public record PurchaseChargeDto(
    Guid Id, Guid ChargeTypeId, string ChargeTypeName, decimal Amount, decimal? OriginalAmount, AllocationBasis AllocationBasis, string? SupplierBillRef,
    Guid? CostAdjustmentId, string? CostAdjustmentNo, IReadOnlyList<PurchaseChargeAllocationDto> Allocations);

public record PurchaseChargeTypeDto(Guid Id, string Code, string Name, bool IsSystem, bool IsActive, short SortOrder);

public record SavePurchaseChargeTypeRequest(
    [Required, MaxLength(32)] string Code,
    [Required, MaxLength(60)] string Name,
    bool IsActive = true,
    short SortOrder = 0);

// ---- landed-cost adjustments

public record CostAdjustmentRequest(
    DateOnly? AdjustmentDate,
    [MaxLength(300)] string? Reason,
    [MaxLength(50)] IReadOnlyList<PurchaseChargeRequest>? Charges,
    [MaxLength(100)] string? IdempotencyKey = null);

public record ReverseCostAdjustmentRequest([MaxLength(300)] string? Reason);

public record CostAdjustmentPreviewLineDto(
    Guid PurchaseOrderLineId, Guid ProductId, string ProductName, Guid PurchaseBatchId, string? InternalBatchNo,
    decimal Allocated, decimal PurchasedBaseQty, decimal RemainingBaseQty, decimal UnitCostBefore, decimal Increment, decimal Capitalised, decimal Variance);

public record CostAdjustmentPreviewDto(decimal Total, decimal Capitalised, decimal Variance, IReadOnlyList<CostAdjustmentPreviewLineDto> Lines);

public record CostAdjustmentLineDto(
    Guid Id, Guid PurchaseOrderLineId, Guid PurchaseBatchId, string? InternalBatchNo, Guid ProductId, string ProductName, Guid? StockLocationId,
    decimal? AllocatedAmount, decimal BaseQty, decimal UnitCostBefore, decimal UnitCostAfter, decimal ValueChange);

public record CostAdjustmentListItemDto(
    Guid Id, string AdjustmentNo, PurchaseCostAdjustmentKind Kind, Guid PurchaseOrderId, string PurchaseNo, DateOnly AdjustmentDate, string Reason,
    decimal TotalAmount, decimal CapitalisedAmount, decimal VarianceAmount, Guid? ReversesAdjustmentId, DateTimeOffset? ReversedAt,
    Guid BranchId, string CreatedByName, DateTimeOffset CreatedAt);

public record CostAdjustmentDetailDto(
    Guid Id, string AdjustmentNo, PurchaseCostAdjustmentKind Kind, Guid PurchaseOrderId, string PurchaseNo, DateOnly AdjustmentDate, string Reason,
    decimal TotalAmount, decimal CapitalisedAmount, decimal VarianceAmount, Guid? ReversesAdjustmentId, DateTimeOffset? ReversedAt,
    Guid BranchId, string CreatedByName, DateTimeOffset CreatedAt,
    IReadOnlyList<PurchaseChargeDto> Charges, IReadOnlyList<CostAdjustmentLineDto> Lines);

// ---- markup rules

public record MarkupRuleDto(
    Guid Id, Guid CategoryId, string CategoryName, Guid? SubcategoryId, string? SubcategoryName, PriceLevel? PriceLevel, decimal MarkupPercent,
    MarkupCostBasis CostBasis, MarkupRoundingMode RoundingMode, RoundingDirection RoundingDirection, bool IsActive, DateTimeOffset UpdatedAt);

public record SaveMarkupRuleRequest(
    [Required] Guid? CategoryId,
    Guid? SubcategoryId,
    PriceLevel? PriceLevel,
    decimal MarkupPercent,
    MarkupRoundingMode RoundingMode = MarkupRoundingMode.None,
    RoundingDirection RoundingDirection = RoundingDirection.Nearest);

// ---- bulk price runs

public record BulkFiltersRequest(
    Guid? CategoryId = null, Guid? SubcategoryId = null, bool Uncategorised = false, Guid? SupplierId = null, [MaxLength(100)] string? Search = null,
    [MaxLength(500)] IReadOnlyList<Guid>? ProductIds = null);

public record BulkPreviewRequest(
    PriceLevel Level, Guid? BranchId, PriceChangeMethod Method, decimal? Percent, MarkupRoundingMode? RoundingMode, RoundingDirection? RoundingDirection,
    [Required] BulkFiltersRequest? Filters, [MaxLength(300)] string? Reason);

public record BulkApplyRequest(bool AcknowledgeBelowCost = false);

public record BulkCountsDto(int Total, int Changed, int Unchanged, int Skipped, int Applied, int Stale, int Failed);

public record BulkFlagsDto(int CappedAtMrp, int BelowCost);

public record BulkLineDto(
    Guid Id, Guid ProductId, string ProductSku, string ProductName, Guid ProductUnitId, string UnitLabel, decimal? OldPrice, decimal? NewPrice, decimal? CostPerUnit, decimal? Mrp,
    decimal? MarginPercent, bool CappedAtMrp, bool BelowCost, PriceChangeLineStatus Status, string? Reason);

public record BulkBatchDto(
    Guid BatchId, PriceChangeBatchStatus Status, PriceChangeMethod Method, decimal? Percent, MarkupRoundingMode? RoundingMode, RoundingDirection? RoundingDirection,
    PriceLevel Level, Guid? BranchId, string Reason, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? AppliedAt, bool AcknowledgedBelowCost,
    string CreatedByName, BulkCountsDto Counts, BulkFlagsDto Flags);

public record BulkPreviewDto(
    Guid BatchId, DateTimeOffset ExpiresAt, BulkCountsDto Counts, BulkFlagsDto Flags, PagedResult<BulkLineDto> Page);

public record BulkFailureDto(Guid ProductUnitId, string Reason);

public record BulkApplyResultDto(int Applied, int Stale, int Unchanged, int Skipped, IReadOnlyList<BulkFailureDto> Failed);

// ---- reports

/// <summary>One change of a selling price (a replacement, or a clear: <see cref="Cleared"/> with no <see cref="NewPrice"/>). <see cref="Source"/> is Manual, Bulk, Rule or ManualEarlier (before R3c).</summary>
public record PriceChangeRowDto(
    DateTimeOffset ChangedAt, Guid? UserId, string UserName, Guid ProductId, string ProductSku, string ProductName, Guid ProductUnitId, string UnitLabel,
    PriceLevel Level, string Scope, Guid? BranchId, string? BranchName, decimal? OldPrice, decimal? NewPrice, decimal? ChangePercent, bool Cleared,
    string Source, Guid? BatchId, string? Reason);

public record CostVarianceRowDto(
    Guid Id, DateTimeOffset OccurredAt, CostVarianceSourceType SourceType, Guid SourceId, string SourceNo, Guid ProductId, string ProductName, Guid PurchaseBatchId,
    decimal BaseQty, decimal Amount, Guid BranchId, string? BranchCode, string? BranchName, string UserName);

public record CostVarianceReportDto(PagedResult<CostVarianceRowDto> Page, decimal TotalAmount);
