using System.ComponentModel.DataAnnotations;
using Sellora.Domain.Entities;

namespace Sellora.Api.Contracts;

// ---- Requests (Phase 04, FI-D29..D33) ----

/// <summary>Creates a Draft shipment out of one source location. TransportReference is mandatory for every mode except Road (vehicles carry it). Header key: Idempotency-Key.</summary>
public record CreateShipmentRequest(
    [Required] Guid? SourceLocationId,
    [Required] TransportMode? TransportMode,
    [Required] TransportVia? TransportVia,
    [MaxLength(120)] string? ProviderName,
    [MaxLength(120)] string? ProviderContact,
    [MaxLength(100)] string? TransportReference,
    DateOnly? PlannedDispatchDate,
    [MaxLength(500)] string? Notes,
    [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

/// <summary>Replaces the header (Draft / Loading only); the source location never changes.</summary>
public record UpdateShipmentRequest(
    [Required] TransportMode? TransportMode,
    [Required] TransportVia? TransportVia,
    [MaxLength(120)] string? ProviderName,
    [MaxLength(120)] string? ProviderContact,
    [MaxLength(100)] string? TransportReference,
    DateOnly? PlannedDispatchDate,
    [MaxLength(500)] string? Notes,
    [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

/// <summary>Own fleet: VehicleId. External provider: ExternalVehicleNumber (+ description). Driver optional in both.</summary>
public record AddShipmentVehicleRequest(
    Guid? VehicleId,
    [MaxLength(40)] string? ExternalVehicleNumber,
    [MaxLength(120)] string? ExternalDescription,
    [MaxLength(120)] string? DriverName,
    [MaxLength(30)] string? DriverPhone,
    [MaxLength(40)] string? SealNumber = null);

/// <summary>FI-D54: replaces the leg's driver and seal details until dispatch (empty clears). The vehicle itself never changes.</summary>
public record UpdateShipmentVehicleRequest(
    [MaxLength(120)] string? DriverName,
    [MaxLength(30)] string? DriverPhone,
    [MaxLength(40)] string? SealNumber);

/// <summary>FI-D57: opens (or answers the live) return leg on the van of this arrived consignment. Header key: Idempotency-Key.</summary>
public record CreateReturnLegRequest([Required] Guid? ConsignmentId);

/// <summary>FI-D57: crates / empties count (not stock); null clears.</summary>
public record SetCratesOutRequest([Range(0, 100000)] int? CratesOut);

/// <summary>FI-D57: crates / empties handed back at the destination; null clears.</summary>
public record SetCratesBackRequest([Range(0, 100000)] int? CratesBack);

/// <summary>FI-D57: the outbound trip a return leg rides back on (its shipment number and van label; never the outbound shipment id).</summary>
public record ShipmentReturnOfDto(Guid ShipmentVehicleId, string ShipmentNo, string? VehicleLabel);

/// <summary>FI-D54: null clears the expected arrival.</summary>
public record SetExpectedArrivalRequest(DateTimeOffset? ExpectedArrivalAt);

public record ShipmentReasonRequest([Required, MaxLength(300)] string Reason);

/// <summary>Quantity to ADD to the allocation of the request line, entered in ProductUnitId (the allocation keeps that unit). FI-D56: ShipmentVehicleId picks the
/// vehicle leg whose consignment for that destination receives it (null = the destination's unassigned consignment). Header key: Idempotency-Key.</summary>
public record AllocateShipmentRequest(
    [Required] Guid? StockTransferLineId,
    [Required] Guid? ProductUnitId,
    [Range(0.001, 999999999)] decimal Quantity,
    Guid? ShipmentVehicleId = null);

/// <summary>FI-D56: moves Quantity (in the allocation line's own unit, not loaded yet) to the same destination's consignment on ShipmentVehicleId
/// (null = unassigned). The reservation follows; the request total is unchanged. Header key: Idempotency-Key.</summary>
public record MoveAllocationRequest(Guid? ShipmentVehicleId, [Range(0.001, 999999999)] decimal Quantity);

/// <summary>New TOTAL quantity in the allocation's unit; 0 cancels the line.</summary>
public record ChangeAllocationRequest([Range(0, 999999999)] decimal Quantity);

/// <summary>Null clears the leg.</summary>
public record AssignConsignmentVehicleRequest(Guid? ShipmentVehicleId);

/// <summary>Absolute loaded quantity of the line in its own unit (lower than before = unload).</summary>
public record LoadConsignmentLineRequest([Required] Guid? ConsignmentLineId, [Range(0, 999999999)] decimal LoadedQuantity);

public record LoadConsignmentRequest([Required, MinLength(1)] List<LoadConsignmentLineRequest> Lines);

public record ReleaseStockReservationRequest([Required, MaxLength(300)] string Reason);

/// <summary>Quantities of one consignment line in the LINE's own unit (ConsignmentLineDto.UnitCode). Lines with all four at 0 are ignored.</summary>
public record ReceiptLineRequest(
    [Required] Guid? ConsignmentLineId,
    [Range(0, 999999999)] decimal AcceptedQuantity,
    [Range(0, 999999999)] decimal DamagedQuantity,
    [Range(0, 999999999)] decimal RejectedQuantity,
    [Range(0, 999999999)] decimal MissingQuantity);

/// <summary>Verifies (records) a receipt; moves no stock. Header key: Idempotency-Key.</summary>
public record RecordReceiptRequest([Required, MinLength(1)] List<ReceiptLineRequest> Lines, [MaxLength(500)] string? Notes, [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

/// <summary>Phase 06 (FI-D39): rejects an unposted receipt for correction. Header key: Idempotency-Key.</summary>
public record RejectReceiptRequest([Required, MaxLength(500)] string Reason, [MaxLength(1)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

/// <summary>Phase 06 (FI-D40): Quantity is in the consignment line's own unit (ConsignmentLineDto.UnitCode).</summary>
public record DispositionLineRequest(
    [Required] Guid? ConsignmentLineId,
    [Required] DispositionBucket? Bucket,
    [Required] DispositionAction? Action,
    [Range(0.000001, 999999999)] decimal Quantity);

/// <summary>Resolves damaged / rejected / missing quantities of POSTED receipts. Header key: Idempotency-Key.</summary>
public record RecordDispositionRequest([Required, MaxLength(500)] string Reason, [Required, MinLength(1)] List<DispositionLineRequest> Lines,
    [MaxLength(1)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

// ---- Responses ----

public record ShipmentListItemDto(
    Guid Id, string ShipmentNo, ShipmentStatus Status, TransportMode TransportMode, TransportVia TransportVia,
    string? ProviderName, string? TransportReference, DateOnly? PlannedDispatchDate,
    StockTransferBranchDto Branch, StockTransferLocationDto Source,
    int ConsignmentCount, int LineCount, int VehicleCount, DateTimeOffset CreatedAt);

public record ShipmentVehicleDto(
    Guid Id, int Sequence, Guid? VehicleId, string? VehicleNumber, string? VehicleName,
    string? ExternalVehicleNumber, string? ExternalDescription, string? DriverName, string? DriverPhone, string? SealNumber = null);

/// <summary>What the request line looked like when the response was built: allocation against request. Remaining = Requested - Closed - Allocated.</summary>
public record ConsignmentLineRequestDto(
    decimal RequestedBaseQty, decimal ClosedBaseQty, decimal DispatchedBaseQty, decimal AllocatedBaseQty, decimal RemainingUnallocatedBaseQty);

public record ConsignmentLineDto(
    Guid Id, Guid StockTransferId, string? TransferNo, Guid StockTransferLineId,
    Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode,
    Guid ProductUnitId, string UnitCode, decimal ConversionFactorToBase,
    decimal EnteredQty, decimal AllocatedBaseQty, decimal LoadedBaseQty, decimal LoadedQty,
    ConsignmentLineStatus Status, ConsignmentLineRequestDto Request, Guid? ReservationId, decimal ReservedBaseQty,
    decimal DispatchedBaseQty, decimal AcceptedBaseQty, decimal DamagedBaseQty, decimal RejectedBaseQty, decimal MissingBaseQty, decimal PostedBaseQty,
    decimal DispositionedDamagedBaseQty = 0, decimal DispositionedRejectedBaseQty = 0, decimal DispositionedMissingBaseQty = 0, decimal OpenDiscrepancyBaseQty = 0);

public record ConsignmentDto(
    Guid Id, string ConsignmentNo, ConsignmentStatus Status,
    StockTransferLocationDto Destination, StockTransferBranchDto DestinationBranch, Guid? ShipmentVehicleId,
    DateTimeOffset? LoadedAt, StockTransferActorDto? Cancelled, string? CancellationReason,
    IReadOnlyList<ConsignmentLineDto> Lines, DateTimeOffset? DispatchedAt,
    DateTimeOffset? ExpectedArrivalAt = null, StockTransferActorDto? Arrived = null, bool Late = false,
    int? CratesOut = null, int? CratesBack = null);

public record ShipmentDto(
    Guid Id, string ShipmentNo, ShipmentStatus Status, TransportMode TransportMode, TransportVia TransportVia,
    string? ProviderName, string? ProviderContact, string? TransportReference, bool TransportReferenceValid,
    DateOnly? PlannedDispatchDate, string? Notes,
    StockTransferBranchDto Branch, StockTransferLocationDto Source,
    IReadOnlyList<ShipmentVehicleDto> Vehicles, IReadOnlyList<ConsignmentDto> Consignments,
    StockTransferActorDto Created, StockTransferActorDto? Updated, StockTransferActorDto? Cancelled, string? CancellationReason,
    StockTransferActorDto? Dispatched, ShipmentReturnOfDto? ReturnOf = null);

/// <summary>The leg of a consignment: the one vehicle that carries it (never the other legs).</summary>
public record ConsignmentLegDto(string? VehicleNumber, string? VehicleName, string? DriverName, string? DriverPhone, string? SealNumber = null);

public record ConsignmentListItemDto(
    Guid Id, string ConsignmentNo, ConsignmentStatus Status, string Direction,
    Guid? ShipmentId, string ShipmentNo, ShipmentStatus ShipmentStatus, TransportMode TransportMode, DateOnly? PlannedDispatchDate,
    StockTransferLocationDto Source, StockTransferLocationDto Destination, StockTransferBranchDto DestinationBranch,
    int LineCount, DateTimeOffset? LoadedAt, DateTimeOffset? DispatchedAt);

public record ConsignmentDetailLineDto(
    Guid Id, string? TransferNo, Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode,
    Guid ProductUnitId, string UnitCode, decimal EnteredQty, decimal AllocatedBaseQty, decimal LoadedBaseQty, decimal LoadedQty,
    decimal DispatchedBaseQty, decimal AcceptedBaseQty, decimal DamagedBaseQty, decimal RejectedBaseQty, decimal MissingBaseQty, decimal PostedBaseQty,
    decimal ConversionFactorToBase,
    decimal DispositionedDamagedBaseQty = 0, decimal DispositionedRejectedBaseQty = 0, decimal DispositionedMissingBaseQty = 0, decimal OpenDiscrepancyBaseQty = 0,
    decimal SendBackPendingDamagedBaseQty = 0, decimal SendBackPendingRejectedBaseQty = 0);

/// <summary>One consignment as its reader sees it. Incoming readers never get ShipmentId, other destinations, vehicles other than this leg, or costs.</summary>
public record ConsignmentDetailDto(
    Guid Id, string ConsignmentNo, ConsignmentStatus Status, string Direction,
    Guid? ShipmentId, string ShipmentNo, ShipmentStatus ShipmentStatus,
    TransportMode TransportMode, TransportVia TransportVia, string? ProviderName, string? TransportReference, DateOnly? PlannedDispatchDate,
    StockTransferLocationDto Source, StockTransferLocationDto Destination, StockTransferBranchDto DestinationBranch,
    ConsignmentLegDto? Leg, DateTimeOffset? LoadedAt, IReadOnlyList<ConsignmentDetailLineDto> Lines, DateTimeOffset? DispatchedAt, int ReceiptCount,
    int DispositionCount = 0, bool HasOpenDiscrepancy = false,
    DateTimeOffset? ExpectedArrivalAt = null, StockTransferActorDto? Arrived = null, bool Late = false,
    int? CratesOut = null, int? CratesBack = null, Guid? ReturnShipmentId = null, string? ReturnShipmentNo = null, string? ReturnOfShipmentNo = null);

public record StockReservationDto(
    Guid Id, StockReservationStatus Status, StockTransferLocationDto Source,
    Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode, decimal BaseQty,
    Guid ShipmentId, string ShipmentNo, Guid ConsignmentId, string ConsignmentNo, Guid ConsignmentLineId,
    StockTransferLocationDto Destination, string? TransferNo,
    DateTimeOffset CreatedAt, string? CreatedBy, int AgeDays,
    DateTimeOffset? ReleasedAt, string? ReleasedBy, string? ReleaseReason, DateTimeOffset? ConsumedAt);

// ---- Phase 05: receipts and transit views (FI-D35..D37) ----

public record ConsignmentReceiptLineDto(
    Guid ConsignmentLineId, Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode,
    Guid ProductUnitId, string UnitCode, decimal ConversionFactorToBase,
    decimal AcceptedQty, decimal AcceptedBaseQty, decimal DamagedQty, decimal DamagedBaseQty,
    decimal RejectedQty, decimal RejectedBaseQty, decimal MissingQty, decimal MissingBaseQty);

/// <summary>One receipt event. Verified = recorded, no stock moved; Posted = the accepted quantity was moved Transit to the destination. ConsignmentStatus / ShipmentStatus are the statuses right now.</summary>
public record ConsignmentReceiptDto(
    Guid Id, Guid ConsignmentId, string ConsignmentNo, ConsignmentStatus ConsignmentStatus, ShipmentStatus ShipmentStatus,
    int Sequence, ConsignmentReceiptStatus Status, StockTransferActorDto Verified, StockTransferActorDto? Posted, string? Notes,
    IReadOnlyList<ConsignmentReceiptLineDto> Lines,
    ReceiptPostingMode PolicyMode = ReceiptPostingMode.Direct, bool RequireSeparation = false,
    StockTransferActorDto? Rejected = null, string? RejectionReason = null, StockTransferActorDto? ApprovedBy = null);

/// <summary>Per product and consignment line (never summed across products). OutstandingBaseQty = dispatched - accounted (nothing verified yet); InTransitBaseQty = dispatched - posted - dispositioned (still physically in Transit). OpenDiscrepancyBaseQty = damaged + rejected + missing - dispositioned (FI-D41).</summary>
public record TransitLineDto(
    Guid ConsignmentLineId, Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode, string UnitCode,
    decimal DispatchedBaseQty, decimal AcceptedBaseQty, decimal DamagedBaseQty, decimal RejectedBaseQty, decimal MissingBaseQty, decimal PostedBaseQty,
    decimal OutstandingBaseQty, decimal InTransitBaseQty,
    decimal DispositionedDamagedBaseQty = 0, decimal DispositionedRejectedBaseQty = 0, decimal DispositionedMissingBaseQty = 0, decimal OpenDiscrepancyBaseQty = 0);

/// <summary>A consignment in (or through) transit. Direction = "outgoing" when the caller reads the shipment's source (ShipmentId present), otherwise "incoming" (no ShipmentId, no other consignments).</summary>
public record TransitItemDto(
    Guid ConsignmentId, string ConsignmentNo, ConsignmentStatus Status, string Direction,
    Guid? ShipmentId, string ShipmentNo, ShipmentStatus ShipmentStatus, TransportMode TransportMode, string? TransportReference,
    StockTransferLocationDto Source, StockTransferLocationDto Destination, StockTransferBranchDto DestinationBranch,
    DateTimeOffset? DispatchedAt, int ReceiptCount, int UnpostedReceiptCount, bool HasDiscrepancy, IReadOnlyList<TransitLineDto> Lines,
    ConsignmentLegDto? Leg = null, DateTimeOffset? ExpectedArrivalAt = null, DateTimeOffset? ArrivedAt = null, bool Late = false,
    int? CratesOut = null, int? CratesBack = null, string? ReturnOfShipmentNo = null);

// ---- FI-D55: vehicle trip board ----

/// <summary>One destination stop of a trip leg. Never quantities summed across products: LineCount / ProductCount only.</summary>
public record VehicleTripStopDto(
    Guid ConsignmentId, string ConsignmentNo, ConsignmentStatus Status,
    StockTransferLocationDto Destination, StockTransferBranchDto DestinationBranch,
    DateTimeOffset? ExpectedArrivalAt, DateTimeOffset? ArrivedAt, bool Late, int LineCount, int ProductCount, int? CratesOut = null, int? CratesBack = null);

/// <summary>A vehicle's leg on one shipment. State: Loading (not dispatched), OnTrip (a stop still in transit), Completed.</summary>
public record VehicleTripDto(
    Guid ShipmentVehicleId, Guid ShipmentId, string ShipmentNo, ShipmentStatus ShipmentStatus, string State,
    StockTransferLocationDto Source, string? DriverName, string? DriverPhone, string? SealNumber,
    DateOnly? PlannedDispatchDate, DateTimeOffset? DispatchedAt, IReadOnlyList<VehicleTripStopDto> Stops, string? ReturnOfShipmentNo = null, int SendBackItems = 0);

/// <summary>A vehicle and its trips. Own-fleet vehicles are listed even when idle; external vehicles only while they have trips.
/// State: OnTrip &gt; Loading &gt; Idle (from the active trips).</summary>
public record VehicleTripBoardItemDto(
    string Key, Guid? VehicleId, string VehicleNumber, string? VehicleName, string? VehicleType, bool External,
    StockTransferBranchDto? AssignedBranch, string State, IReadOnlyList<VehicleTripDto> Active, IReadOnlyList<VehicleTripDto> Recent,
    bool AwayOnReturn = false);

// ---- Phase 06: dispositions (FI-D40) ----

public record ConsignmentDispositionLineDto(
    Guid ConsignmentLineId, Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode,
    Guid ProductUnitId, string UnitCode, decimal ConversionFactorToBase,
    DispositionBucket Bucket, DispositionAction Action, decimal Quantity, decimal BaseQty);

/// <summary>One append-only disposition event. ConsignmentStatus / ShipmentStatus are the statuses right now.</summary>
public record ConsignmentDispositionDto(
    Guid Id, Guid ConsignmentId, string ConsignmentNo, ConsignmentStatus ConsignmentStatus, ShipmentStatus ShipmentStatus,
    int Sequence, string Reason, StockTransferActorDto By, IReadOnlyList<ConsignmentDispositionLineDto> Lines);

/// <summary>Own-fleet vehicle a shipment planner may add (GET /shipments/{id}/eligible-vehicles); AssignedBranchId null = central vehicle.</summary>
public record ShipmentEligibleVehicleDto(Guid Id, string VehicleNumber, string VehicleName, string VehicleType, Guid? AssignedBranchId, bool IsActive);

// ---- FI-D58: send back on the van ----

/// <summary>Quantity in the consignment line's own unit of its Damaged or Rejected bucket.</summary>
public record SendBackLineRequest([Required] Guid? ConsignmentLineId, [Required] DispositionBucket? Bucket, [Range(0.000001, 999999999)] decimal Quantity);

/// <summary>Earmarks posted, still-open damaged / rejected goods onto the van's return trip. Header key: Idempotency-Key.</summary>
public record CreateSendBackRequest([Required, MinLength(1)] List<SendBackLineRequest> Lines, [MaxLength(500)] string? Notes, [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

/// <summary>What the warehouse counted per send-back line, in the line's own unit (0 = nothing arrived).</summary>
public record ReceiveSendBackLineRequest([Required] Guid? SendBackLineId, [Range(0, 999999999)] decimal ReceivedQuantity);

/// <summary>Every line must be counted. Header key: Idempotency-Key.</summary>
public record ReceiveSendBackRequest([Required, MinLength(1)] List<ReceiveSendBackLineRequest> Lines);

public record SendBackLineDto(
    Guid Id, Guid ConsignmentLineId, Guid ProductId, string? ProductSku, string? ProductName, string? BaseUnitCode, string UnitCode, decimal ConversionFactorToBase,
    DispositionBucket Bucket, decimal EnteredQty, decimal BaseQty, decimal? ReceivedBaseQty);

/// <summary>Direction "returning" = the caller reads the warehouse it comes back to (counts it); "sending" = the caller reads the branch that sent it.</summary>
public record SendBackDto(
    Guid Id, Guid ConsignmentId, string ConsignmentNo, int Sequence, SendBackStatus Status, string Direction,
    Guid ReturnShipmentId, string ReturnShipmentNo, string? VehicleLabel,
    StockTransferLocationDto Warehouse, StockTransferLocationDto Branch, string? Notes,
    StockTransferActorDto Created, DateTimeOffset? DispatchedAt, StockTransferActorDto? Received, StockTransferActorDto? Cancelled,
    IReadOnlyList<SendBackLineDto> Lines);
