using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// FI-D58: damaged / rejected quantity of a delivered consignment (posted receipts only) that rides back to the shipment source on the van's return leg.
/// The goods stay in the Transit location throughout; the warehouse's count is booked Transit → source (a Return-to-source disposition, <see cref="DispositionId"/>);
/// any shortfall stays an open discrepancy on the consignment line.
/// </summary>
public class ConsignmentSendBack : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }
    /// <summary>The delivered (outbound) consignment the goods came on.</summary>
    public Guid ConsignmentId { get; set; }
    /// <summary>The van's return leg (a shipment with ReturnOfShipmentVehicleId) carrying them back.</summary>
    public Guid ReturnShipmentId { get; set; }
    public int Sequence { get; set; }
    public SendBackStatus Status { get; set; } = SendBackStatus.Planned;
    public string? Notes { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public DateTimeOffset? ReceivedAt { get; set; }
    public Guid? ReceivedByUserId { get; set; }
    public Guid? DispositionId { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByUserId { get; set; }

    public List<ConsignmentSendBackLine> Lines { get; set; } = [];
}

/// <summary>One consignment line / bucket sent back: the quantity (line unit snapshot) and, once counted, what the warehouse received.</summary>
public class ConsignmentSendBackLine : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }
    public Guid SendBackId { get; set; }
    public Guid ConsignmentLineId { get; set; }
    public DispositionBucket Bucket { get; set; }
    public decimal EnteredQty { get; set; }
    public decimal BaseQty { get; set; }
    public decimal? ReceivedBaseQty { get; set; }
}
