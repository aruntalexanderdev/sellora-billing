using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// FI-D29 / FI-D56: the part of a <see cref="Shipment"/> bound for ONE destination location on ONE vehicle leg (at most one non-cancelled per destination per leg, plus at most one without a leg; partial unique indexes).
/// <see cref="ShipmentVehicleId"/> is the leg carrying it; the composite FK (ShipmentId, ShipmentVehicleId) keeps it inside the same shipment.
/// "Destination differs from the shipment source" crosses tables and is a service rule.
/// </summary>
public class Consignment : ICompanyOwned
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; }
    public Guid ShipmentId { get; set; }
    public required string ConsignmentNo { get; set; }

    public Guid DestinationLocationId { get; set; }
    public Guid? DestinationBranchId { get; set; }
    public Guid? ShipmentVehicleId { get; set; }

    public ConsignmentStatus Status { get; set; } = ConsignmentStatus.Planned;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public DateTimeOffset? LoadedAt { get; set; }
    public Guid? LoadedByUserId { get; set; }
    /// <summary>FI-D34: set iff Status is InTransit/PartiallyReceived/Received (DB CHECK).</summary>
    public DateTimeOffset? DispatchedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public string? CancellationReason { get; set; }

    /// <summary>FI-D54: planner's expected arrival at the destination (Planned..InTransit, cleared never; informational, drives the "Late" flag).</summary>
    public DateTimeOffset? ExpectedArrivalAt { get; set; }
    /// <summary>FI-D53: the vehicle reached the destination (gate-in), before or at the first receipt. Status stays InTransit; set only once dispatched (DB CHECK).</summary>
    public DateTimeOffset? ArrivedAt { get; set; }
    public Guid? ArrivedByUserId { get; set; }

    /// <summary>FI-D57: returnable crates / empties sent with this consignment (count only, not stock); set by the source until dispatch.</summary>
    public int? CratesOut { get; set; }
    /// <summary>FI-D57: crates / empties handed back to the driver at the destination; set by the destination once dispatched.</summary>
    public int? CratesBack { get; set; }

    public List<ConsignmentLine> Lines { get; set; } = [];
}
