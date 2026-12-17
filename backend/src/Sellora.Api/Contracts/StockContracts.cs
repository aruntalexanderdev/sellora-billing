using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;

namespace Sellora.Api.Contracts;

public record StockOverviewItemDto(
    Guid ProductId, string Sku, string Name, string? Category, string BaseUnitLabel,
    decimal QuantityOnHand, decimal AverageCost, decimal StockValue, StockStatus Status,
    IReadOnlyList<StockLocationBalanceDto>? Locations = null,
    int BaseDecimalPlaces = 0, IReadOnlyList<BreakdownUnitDto>? BreakdownUnits = null,
    Guid? CategoryId = null, string? SubcategoryName = null,
    // R1 (D2): set only in the Company view; one row per product and branch ("Branch"), company-level locations ("Company") or the all-branch total ("Total", all-branch members only).
    Guid? BranchId = null, string? BranchCode = null, string? BranchName = null, string? ScopeGroup = null
);

/// <summary>Phase 7: one unit of a product for the client-side stock breakdown (Factor = base units per 1 of this unit).</summary>
public sealed record BreakdownUnitDto(Guid ProductUnitId, string UnitCode, string Label, decimal Factor, bool IsBaseUnit);

public record StockMovementDto(
    Guid Id, DateTimeOffset OccurredAt, StockMovementType Type, decimal QuantityBaseUnits,
    string ReferenceType, string ReferenceNo, string UserName, string? Notes,
    Guid? PurchaseBatchId, string? InternalBatchNo,
    AdjustmentType? ReasonCode, decimal? EnteredQuantity, Guid? EnteredProductUnitId, string? EnteredUnitCode,
    decimal? ConversionFactorSnapshot, int? EnteredDecimalPlaces, int BaseDecimalPlaces,
    Guid? StockLocationId = null, string? StockLocationCode = null, string? StockLocationName = null,
    Guid? ReferenceId = null
);

public record StockBatchDto(
    Guid Id, DateTimeOffset CreatedAt, string SourceType, string SourceRefNo,
    decimal PurchasedBaseQty, decimal RemainingBaseQty, decimal UnitCost,
    string InternalBatchNo, string? SupplierBatchNumber, DateOnly ReceivedDate,
    Guid? PurchaseOrderId, Guid? PurchaseOrderLineId, Guid? StockAdjustmentId = null,
    IReadOnlyList<StockBatchLocationDto>? Locations = null,
    // R3a: batch MRP as entered, and the factor of the unit it was entered in (per-base MRP = Mrp / MrpUnitFactor).
    decimal? Mrp = null, decimal? MrpUnitFactor = null
);

/// <summary>R3a (OQ11): corrects a batch's MRP. <see cref="Mrp"/> is per <see cref="ProductUnitId"/> (tax-inclusive, base currency, &gt; 0, at most 4 decimals); null removes it.
/// <see cref="Reason"/> is required and audited.</summary>
public record CorrectBatchMrpRequest([Required] Guid? ProductUnitId, decimal? Mrp, [Required, MaxLength(500)] string? Reason);

/// <summary>One sale line's draw on a batch — the batch → sale trail shown from Stock Details.</summary>
public record BatchConsumptionDto(
    Guid SalesInvoiceId, string InvoiceNo, DateOnly InvoiceDate, SalesStatus SaleStatus,
    string ProductName, decimal QtyBaseUnits, decimal ReturnedQtyBaseUnits, decimal UnitCost
);

public record StockDetailDto(
    Guid ProductId, string Sku, string Name, string? Category, string BaseUnitLabel, string TaxLabel,
    decimal QuantityOnHand, decimal AverageCost, decimal StockValue, decimal ReorderLevel, StockStatus Status,
    IReadOnlyList<StockMovementDto> Movements, IReadOnlyList<StockBatchDto> Batches,
    IReadOnlyList<StockLocationBalanceDto>? Locations = null,
    int BaseDecimalPlaces = 0, IReadOnlyList<BreakdownUnitDto>? BreakdownUnits = null,
    Guid? CategoryId = null, string? SubcategoryName = null,
    // ---- R3b: where ReorderLevel/Status come from: this branch's own setting, or the product (company) level.
    ReorderLevelSource ReorderLevelSource = ReorderLevelSource.Company
);

/// <summary>R3b: which level a stock status was computed with.</summary>
public enum ReorderLevelSource { Company, Branch }

/// <summary>Phase 8: one product's stock at one location (base units; never summed across products).</summary>
public record StockLocationBalanceDto(
    Guid LocationId, string Code, string Name, string Type, decimal Qty, decimal AvgCost, decimal Value,
    decimal ReservedQuantity = 0, decimal AvailableQuantity = 0
);

/// <summary>Phase 8: remaining quantity of one batch at one location.</summary>
public record StockBatchLocationDto(Guid LocationId, string Code, string Name, decimal Qty);
