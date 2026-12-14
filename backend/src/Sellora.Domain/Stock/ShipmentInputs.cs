using Sellora.Domain.Entities;

namespace Sellora.Domain.Stock;

/// <summary>FI-D29: creates a Draft shipment out of ONE source location. The transport reference is validated per mode (field "transportReference").</summary>
public sealed record CreateShipmentInput(
    Guid SourceLocationId,
    TransportMode TransportMode,
    TransportVia TransportVia,
    string? ProviderName,
    string? ProviderContact,
    string? TransportReference,
    DateOnly? PlannedDispatchDate,
    string? Notes,
    string? IdempotencyKey = null)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

/// <summary>Replaces the editable header fields (Draft / Loading only). The source location never changes.</summary>
public sealed record UpdateShipmentInput(
    TransportMode TransportMode,
    TransportVia TransportVia,
    string? ProviderName,
    string? ProviderContact,
    string? TransportReference,
    DateOnly? PlannedDispatchDate,
    string? Notes)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

/// <summary>A vehicle leg: exactly one of <paramref name="VehicleId"/> (own fleet) or <paramref name="ExternalVehicleNumber"/> (external provider).</summary>
public sealed record ShipmentVehicleInput(
    Guid? VehicleId,
    string? ExternalVehicleNumber,
    string? ExternalDescription,
    string? DriverName,
    string? DriverPhone,
    string? SealNumber = null);

/// <summary>FI-D54: replaces a leg's driver and seal details (Draft / Loading / ReadyToDispatch). The vehicle itself never changes (remove and add instead).</summary>
public sealed record UpdateShipmentVehicleInput(string? DriverName, string? DriverPhone, string? SealNumber);

/// <summary>Allocates <paramref name="Quantity"/> (entered in <paramref name="ProductUnitId"/>) of one request line to the shipment; adds to an existing allocation.</summary>
public sealed record AllocateShipmentInput(Guid StockTransferLineId, Guid ProductUnitId, decimal Quantity, string? IdempotencyKey = null, Guid? ShipmentVehicleId = null);

/// <summary>FI-D56: moves <paramref name="Quantity"/> (in the line's own unit) of an allocation to the consignment of the same destination on
/// <paramref name="ShipmentVehicleId"/> (null = the destination's unassigned consignment). The reservation follows; the request total is unchanged.</summary>
public sealed record MoveAllocationInput(Guid? ShipmentVehicleId, decimal Quantity, string? IdempotencyKey = null);

/// <summary>New TOTAL entered quantity (in the allocation's own unit) of a consignment line; 0 cancels the line.</summary>
public sealed record ChangeAllocationInput(decimal Quantity, string? IdempotencyKey = null);

/// <summary>Loaded quantity of one consignment line in the line's unit (absolute, not a delta; lower values unload).</summary>
public sealed record LoadConsignmentLineInput(Guid ConsignmentLineId, decimal LoadedQuantity);

public sealed record LoadConsignmentInput(IReadOnlyList<LoadConsignmentLineInput> Lines, string? IdempotencyKey = null);

/// <summary>FI-D34: dispatches a ReadyToDispatch shipment. Header key: Idempotency-Key.</summary>
public sealed record DispatchShipmentInput(string? IdempotencyKey = null);

/// <summary>FI-D35: quantities of one consignment line, entered in the line's own unit. Accepted + damaged + rejected + missing of all receipts must not exceed what was dispatched.</summary>
public sealed record ReceiptLineInput(Guid ConsignmentLineId, decimal AcceptedQuantity, decimal DamagedQuantity, decimal RejectedQuantity, decimal MissingQuantity);

public sealed record RecordReceiptInput(IReadOnlyList<ReceiptLineInput> Lines, string? Notes, string? IdempotencyKey = null)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

public sealed record PostReceiptInput(string? IdempotencyKey = null);

/// <summary>Phase 06 (FI-D39): approving a PendingApproval receipt posts it (same effect as a direct post).</summary>
public sealed record ApproveReceiptInput(string? IdempotencyKey = null);

/// <summary>Phase 06 (FI-D39): rejecting an unposted receipt for correction; the reason is mandatory.</summary>
public sealed record RejectReceiptInput(string? Reason, string? IdempotencyKey = null)
{
    /// <summary>AI-assist audit marker (D16): only <c>reason</c>.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

/// <summary>Phase 06 (FI-D40): <see cref="Quantity"/> is in the consignment line's own unit.</summary>
public sealed record DispositionLineInput(Guid ConsignmentLineId, DispositionBucket Bucket, DispositionAction Action, decimal Quantity);

public sealed record RecordDispositionInput(string? Reason, IReadOnlyList<DispositionLineInput> Lines, string? IdempotencyKey = null)
{
    /// <summary>AI-assist audit marker (D16): only <c>reason</c>.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

/// <summary>FI-D58: quantity (consignment line's own unit) of one line's Damaged or Rejected bucket to send back on the van.</summary>
public sealed record SendBackLineInput(Guid ConsignmentLineId, DispositionBucket Bucket, decimal Quantity);

public sealed record CreateSendBackInput(IReadOnlyList<SendBackLineInput> Lines, string? Notes, string? IdempotencyKey = null)
{
    /// <summary>AI-assist audit marker (D7); null when absent.</summary>
    public IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? AiAssistedFields { get; init; }
}

/// <summary>FI-D58: what the warehouse counted for one send-back line, in the line's own unit (0 = nothing arrived).</summary>
public sealed record ReceiveSendBackLineInput(Guid SendBackLineId, decimal ReceivedQuantity);

public sealed record ReceiveSendBackInput(IReadOnlyList<ReceiveSendBackLineInput> Lines, string? IdempotencyKey = null);
