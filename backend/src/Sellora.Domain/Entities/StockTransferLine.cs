using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// One product on a <see cref="StockTransfer"/>. Request snapshot (unit, code, factor, qty, base qty) is written at create; the
/// dispatch snapshot (all-or-none, DB CHECK) at dispatch, in any active unit of the product. Base quantities are never rounded:
/// entered qty x factor = base qty exactly (DB CHECK). The five counters are base quantities settled out of the dispatched quantity;
/// outstanding = DispatchedBaseQty - Received - Damaged - WrittenOff - Returned - AcceptedCorrection.
/// </summary>
public class StockTransferLine : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }
    public Guid TransferId { get; set; }
    public int LineNo { get; set; }

    public Guid ProductId { get; set; }

    /// <summary>Print snapshot (PD-D27): product display name at request time. Null on rows older than the snapshot until the post-deploy backfill; the print builder falls back to the live master.</summary>
    public string? ProductName { get; set; }

    /// <summary>Print snapshot (PD-D27, CGST Rule 55): HSN at request time (product, else its subcategory). Null when the product has no HSN.</summary>
    public string? HsnCode { get; set; }

    // Request snapshot.
    public Guid ProductUnitId { get; set; }
    public Guid UnitId { get; set; }
    public required string UnitCode { get; set; }
    public decimal ConversionFactorToBase { get; set; }
    public decimal RequestedQty { get; set; }
    public decimal RequestedBaseQty { get; set; }

    // Dispatch snapshot: null until the transfer is dispatched (a dispatched-as-zero line has the snapshot with DispatchedBaseQty 0).
    public Guid? DispatchProductUnitId { get; set; }
    public Guid? DispatchUnitId { get; set; }
    public string? DispatchUnitCode { get; set; }
    public decimal? DispatchFactor { get; set; }
    public decimal? DispatchedQty { get; set; }

    /// <summary>Base quantity dispatched (0 until dispatch).</summary>
    public decimal DispatchedBaseQty { get; set; }

    /// <summary>
    /// Quantity approved, in the requested unit (and its base equivalent); null until approval. Approving less closes the difference:
    /// ClosedBaseQty = RequestedBaseQty - ApprovedBaseQty at approval, so Remaining keeps its single formula.
    /// </summary>
    public decimal? ApprovedQty { get; set; }
    public decimal? ApprovedBaseQty { get; set; }

    /// <summary>FI-D27: base quantity allocated to shipments (maintained by Phase 04). Default 0.</summary>
    public decimal AllocatedBaseQty { get; set; }

    /// <summary>FI-D27: base quantity of the request closed without dispatch. Remaining = Requested - Closed - Dispatched. Default 0.</summary>
    public decimal ClosedBaseQty { get; set; }

    public decimal ReceivedBaseQty { get; set; }
    public decimal DamagedBaseQty { get; set; }
    public decimal WrittenOffBaseQty { get; set; }
    public decimal ReturnedBaseQty { get; set; }

    /// <summary>FI-D40: base quantity accepted into the destination by a disposition (AcceptToDestination), mirroring the batch rows' counter. Distinct from ReceivedBaseQty (posted-receipt accepted quantity).</summary>
    public decimal AcceptedCorrectionBaseQty { get; set; }

    public List<StockTransferLineBatch> Batches { get; set; } = [];
}
