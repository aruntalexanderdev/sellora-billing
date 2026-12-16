using Sellora.Domain.Entities;

namespace Sellora.Domain.Stock;

/// <summary>A stock adjustment as entered: <paramref name="Quantity"/> is in the product unit
/// <paramref name="ProductUnitId"/> (any active unit of the product); <paramref name="UnitCost"/> is per entered unit and
/// required for increases only (ignored for decreases). The service converts both to base units once, at posting.</summary>
/// <summary>R3a: <paramref name="Mrp"/> is per <paramref name="ProductUnitId"/> (a unit of the batch's product), tax-inclusive, base currency; null removes the batch MRP.</summary>
public sealed record CorrectBatchMrpInput(Guid ProductUnitId, decimal? Mrp, string? Reason);

public sealed record CreateAdjustmentInput(
    Guid ProductId,
    Guid ProductUnitId,
    AdjustmentType Type,
    AdjustmentDirection Direction,
    decimal Quantity,
    decimal? UnitCost,
    string? Reason,
    string? IdempotencyKey = null,
    Guid? StockLocationId = null,
    // R3a: MRP per entered unit (tax-inclusive, base currency, > 0, at most 4 decimals); increases only.
    decimal? Mrp = null
)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}
