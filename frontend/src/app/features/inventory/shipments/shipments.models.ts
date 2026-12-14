import type { AiAssistedFieldRequest } from '../../../shared/ai/ai.models';
import type { StockTransferActor, StockTransferBranch, StockTransferLocation } from '../stock-transfers/stock-transfers.models';

/** Mirrors Domain/Entities/ShipmentEnums.cs (string enums). */
export type ShipmentStatus = 'Draft' | 'Loading' | 'ReadyToDispatch' | 'Dispatched' | 'PartiallyDelivered' | 'Delivered' | 'Completed' | 'Cancelled';
export type TransportMode = 'Road' | 'Air' | 'Sea' | 'Rail' | 'Courier' | 'HandCarry';
export type TransportVia = 'OwnFleet' | 'ExternalProvider';
export type ConsignmentStatus = 'Planned' | 'Loaded' | 'InTransit' | 'PartiallyReceived' | 'Received' | 'Reconciled' | 'Cancelled';
/** Phase 06 (FI-D39): PendingApproval under SupervisorApproval; RejectedForCorrection = rejected before posting (quantities released). */
export type ConsignmentReceiptStatus = 'Verified' | 'PendingApproval' | 'RejectedForCorrection' | 'Posted';
export type ReceiptPostingMode = 'Direct' | 'SupervisorApproval';
export type DispositionBucket = 'Damaged' | 'Rejected' | 'Missing';
export type DispositionAction = 'WriteOff' | 'ReturnToSource' | 'AcceptToDestination';
export type ConsignmentLineStatus = 'Active' | 'Cancelled';
export type StockReservationStatus = 'Active' | 'Released' | 'Consumed';

export const SHIPMENT_STATUSES: ShipmentStatus[] = ['Draft', 'Loading', 'ReadyToDispatch', 'Dispatched', 'PartiallyDelivered', 'Delivered', 'Completed', 'Cancelled'];
export const TRANSPORT_MODES: TransportMode[] = ['Road', 'Air', 'Sea', 'Rail', 'Courier', 'HandCarry'];
export const RESERVATION_STATUSES: StockReservationStatus[] = ['Active', 'Released', 'Consumed'];

// ---- Requests (Api/Contracts/ShipmentContracts.cs) ----

export interface CreateShipmentRequest {
  sourceLocationId: string;
  transportMode: TransportMode;
  transportVia: TransportVia;
  providerName: string | null;
  providerContact: string | null;
  transportReference: string | null;
  plannedDispatchDate: string | null;
  notes: string | null;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export type UpdateShipmentRequest = Omit<CreateShipmentRequest, 'sourceLocationId'>;

export interface AddShipmentVehicleRequest {
  vehicleId: string | null;
  externalVehicleNumber: string | null;
  externalDescription: string | null;
  driverName: string | null;
  driverPhone: string | null;
  sealNumber?: string | null;
}

export interface AllocateShipmentRequest {
  /** FI-D56: the vehicle leg whose consignment for the destination receives it; null / absent = the destination's unassigned consignment. */
  shipmentVehicleId?: string | null;
  stockTransferLineId: string;
  productUnitId: string;
  quantity: number;
}

export interface LoadConsignmentLineRequest {
  consignmentLineId: string;
  loadedQuantity: number;
}

export interface LoadConsignmentRequest {
  lines: LoadConsignmentLineRequest[];
}

// ---- Responses ----

export interface ShipmentListItem {
  id: string;
  shipmentNo: string;
  status: ShipmentStatus;
  transportMode: TransportMode;
  transportVia: TransportVia;
  providerName: string | null;
  transportReference: string | null;
  plannedDispatchDate: string | null;
  branch: StockTransferBranch;
  source: StockTransferLocation;
  consignmentCount: number;
  lineCount: number;
  vehicleCount: number;
  createdAt: string;
}

export interface ShipmentVehicle {
  id: string;
  sequence: number;
  vehicleId: string | null;
  vehicleNumber: string | null;
  vehicleName: string | null;
  externalVehicleNumber: string | null;
  externalDescription: string | null;
  driverName: string | null;
  driverPhone: string | null;
  /** FI-D54: seal applied to the loaded vehicle; editable until dispatch. */
  sealNumber?: string | null;
}

/** FI-D54: PUT /shipments/{id}/vehicles/{legId} - replaces driver and seal (empty clears). */
export interface UpdateShipmentVehicleRequest {
  driverName: string | null;
  driverPhone: string | null;
  sealNumber: string | null;
}

export interface ConsignmentLineRequestInfo {
  requestedBaseQty: number;
  closedBaseQty: number;
  dispatchedBaseQty: number;
  allocatedBaseQty: number;
  remainingUnallocatedBaseQty: number;
}

export interface ConsignmentLine {
  id: string;
  stockTransferId: string;
  transferNo: string | null;
  stockTransferLineId: string;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  productUnitId: string;
  unitCode: string;
  conversionFactorToBase: number;
  enteredQty: number;
  allocatedBaseQty: number;
  loadedBaseQty: number;
  loadedQty: number;
  status: ConsignmentLineStatus;
  request: ConsignmentLineRequestInfo;
  reservationId: string | null;
  reservedBaseQty: number;
  dispatchedBaseQty: number;
  acceptedBaseQty: number;
  damagedBaseQty: number;
  rejectedBaseQty: number;
  missingBaseQty: number;
  postedBaseQty: number;
  dispositionedDamagedBaseQty: number;
  dispositionedRejectedBaseQty: number;
  dispositionedMissingBaseQty: number;
  openDiscrepancyBaseQty: number;
}

export interface Consignment {
  id: string;
  consignmentNo: string;
  status: ConsignmentStatus;
  destination: StockTransferLocation;
  destinationBranch: StockTransferBranch;
  shipmentVehicleId: string | null;
  loadedAt: string | null;
  cancelled: StockTransferActor | null;
  cancellationReason: string | null;
  lines: ConsignmentLine[];
  dispatchedAt: string | null;
  /** FI-D54 / D53 */
  expectedArrivalAt?: string | null;
  arrived?: StockTransferActor | null;
  late?: boolean;
  /** FI-D57 crates / empties (count, not stock). */
  cratesOut?: number | null;
  cratesBack?: number | null;
}

export interface Shipment {
  id: string;
  shipmentNo: string;
  status: ShipmentStatus;
  transportMode: TransportMode;
  transportVia: TransportVia;
  providerName: string | null;
  providerContact: string | null;
  transportReference: string | null;
  transportReferenceValid: boolean;
  plannedDispatchDate: string | null;
  notes: string | null;
  branch: StockTransferBranch;
  source: StockTransferLocation;
  vehicles: ShipmentVehicle[];
  consignments: Consignment[];
  created: StockTransferActor;
  updated: StockTransferActor | null;
  cancelled: StockTransferActor | null;
  cancellationReason: string | null;
  dispatched: StockTransferActor | null;
  /** FI-D57: set on a return leg - the outbound trip (shipment no, van) it rides back on. */
  returnOf?: { shipmentVehicleId: string; shipmentNo: string; vehicleLabel: string | null } | null;
}

export interface ShipmentListQuery {
  status?: ShipmentStatus;
  mode?: TransportMode;
  sourceLocationId?: string | null;
  search?: string;
  /** FI-D43d: shipments carrying any line of this transfer request. */
  stockTransferId?: string | null;
  page?: number;
  pageSize?: number;
}

// ---- Consignments (incoming / outgoing readers) ----

export type ConsignmentDirection = 'incoming' | 'outgoing';

export interface ConsignmentListItem {
  id: string;
  consignmentNo: string;
  status: ConsignmentStatus;
  direction: ConsignmentDirection;
  shipmentId: string | null;
  shipmentNo: string;
  shipmentStatus: ShipmentStatus;
  transportMode: TransportMode;
  plannedDispatchDate: string | null;
  source: StockTransferLocation;
  destination: StockTransferLocation;
  destinationBranch: StockTransferBranch;
  lineCount: number;
  loadedAt: string | null;
  dispatchedAt: string | null;
}

export interface ConsignmentDetailLine {
  id: string;
  transferNo: string | null;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  productUnitId: string;
  unitCode: string;
  enteredQty: number;
  allocatedBaseQty: number;
  loadedBaseQty: number;
  loadedQty: number;
  dispatchedBaseQty: number;
  acceptedBaseQty: number;
  damagedBaseQty: number;
  rejectedBaseQty: number;
  missingBaseQty: number;
  postedBaseQty: number;
  conversionFactorToBase: number;
  dispositionedDamagedBaseQty: number;
  dispositionedRejectedBaseQty: number;
  dispositionedMissingBaseQty: number;
  openDiscrepancyBaseQty: number;
  /** FI-D58: damaged / rejected earmarked by a live send-back (not open to Resolve or another send-back). */
  sendBackPendingDamagedBaseQty?: number;
  sendBackPendingRejectedBaseQty?: number;
}

export interface ConsignmentLeg {
  vehicleNumber: string | null;
  vehicleName: string | null;
  driverName: string | null;
  driverPhone: string | null;
  sealNumber?: string | null;
}

export interface ConsignmentDetail {
  id: string;
  consignmentNo: string;
  status: ConsignmentStatus;
  direction: ConsignmentDirection;
  /** Null for incoming readers (never leaked). */
  shipmentId: string | null;
  shipmentNo: string;
  shipmentStatus: ShipmentStatus;
  transportMode: TransportMode;
  transportVia: TransportVia;
  providerName: string | null;
  transportReference: string | null;
  plannedDispatchDate: string | null;
  source: StockTransferLocation;
  destination: StockTransferLocation;
  destinationBranch: StockTransferBranch;
  leg: ConsignmentLeg | null;
  loadedAt: string | null;
  lines: ConsignmentDetailLine[];
  dispatchedAt: string | null;
  receiptCount: number;
  dispositionCount: number;
  hasOpenDiscrepancy: boolean;
  expectedArrivalAt?: string | null;
  arrived?: StockTransferActor | null;
  late?: boolean;
  /** FI-D57 */
  cratesOut?: number | null;
  cratesBack?: number | null;
  /** The live return leg riding back on this consignment's van, if any. */
  returnShipmentId?: string | null;
  returnShipmentNo?: string | null;
  /** Set when this consignment itself travels on a return leg. */
  returnOfShipmentNo?: string | null;
}

export interface ConsignmentListQuery {
  direction: ConsignmentDirection;
  status?: ConsignmentStatus;
  shipmentId?: string;
  sourceLocationId?: string | null;
  destinationLocationId?: string | null;
  search?: string;
  page?: number;
  pageSize?: number;
}

// ---- Reservations ----

export interface StockReservation {
  id: string;
  status: StockReservationStatus;
  source: StockTransferLocation;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  baseQty: number;
  shipmentId: string;
  shipmentNo: string;
  consignmentId: string;
  consignmentNo: string;
  consignmentLineId: string;
  destination: StockTransferLocation;
  transferNo: string | null;
  createdAt: string;
  createdBy: string | null;
  ageDays: number;
  releasedAt: string | null;
  releasedBy: string | null;
  releaseReason: string | null;
  consumedAt: string | null;
}

export interface ReservationListQuery {
  locationId?: string | null;
  productId?: string | null;
  status?: StockReservationStatus;
  page?: number;
  pageSize?: number;
}

// ---- Receipts (Phase 05, FI-D35) ----

export interface ReceiptLineRequest {
  consignmentLineId: string;
  acceptedQuantity: number;
  damagedQuantity: number;
  rejectedQuantity: number;
  missingQuantity: number;
}

/** Quantities are entered in the consignment line's own unit (`ConsignmentDetailLine.unitCode`). */
export interface RecordReceiptRequest {
  lines: ReceiptLineRequest[];
  notes?: string | null;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export interface ConsignmentReceiptLine {
  consignmentLineId: string;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  productUnitId: string;
  unitCode: string;
  conversionFactorToBase: number;
  acceptedQty: number;
  acceptedBaseQty: number;
  damagedQty: number;
  damagedBaseQty: number;
  rejectedQty: number;
  rejectedBaseQty: number;
  missingQty: number;
  missingBaseQty: number;
}

export interface ConsignmentReceipt {
  id: string;
  consignmentId: string;
  consignmentNo: string;
  consignmentStatus: ConsignmentStatus;
  shipmentStatus: ShipmentStatus;
  sequence: number;
  status: ConsignmentReceiptStatus;
  verified: StockTransferActor;
  posted: StockTransferActor | null;
  notes: string | null;
  lines: ConsignmentReceiptLine[];
  /** Policy snapshotted when the receipt was recorded; later settings changes never alter it. */
  policyMode: ReceiptPostingMode;
  requireSeparation: boolean;
  rejected: StockTransferActor | null;
  rejectionReason: string | null;
  /** Supervisor receipts only: who approved (= posted) it. */
  approvedBy: StockTransferActor | null;
}

export interface RejectReceiptRequest {
  reason: string;
}

// ---- Dispositions (Phase 06, FI-D40) ----

/** Quantity is in the consignment line's own unit. */
export interface DispositionLineRequest {
  consignmentLineId: string;
  bucket: DispositionBucket;
  action: DispositionAction;
  quantity: number;
}

export interface RecordDispositionRequest {
  reason: string;
  lines: DispositionLineRequest[];
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export interface ConsignmentDispositionLine {
  consignmentLineId: string;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  productUnitId: string;
  unitCode: string;
  conversionFactorToBase: number;
  bucket: DispositionBucket;
  action: DispositionAction;
  quantity: number;
  baseQty: number;
}

export interface ConsignmentDisposition {
  id: string;
  consignmentId: string;
  consignmentNo: string;
  consignmentStatus: ConsignmentStatus;
  shipmentStatus: ShipmentStatus;
  sequence: number;
  reason: string;
  by: StockTransferActor;
  lines: ConsignmentDispositionLine[];
}

// ---- Transit (Phase 05, FI-D37) ----

export type TransitView = 'current' | 'incoming' | 'outgoing' | 'completed' | 'discrepancies';
export const TRANSIT_VIEWS: TransitView[] = ['current', 'incoming', 'outgoing', 'completed', 'discrepancies'];

export interface TransitLine {
  consignmentLineId: string;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  unitCode: string;
  dispatchedBaseQty: number;
  acceptedBaseQty: number;
  damagedBaseQty: number;
  rejectedBaseQty: number;
  missingBaseQty: number;
  postedBaseQty: number;
  outstandingBaseQty: number;
  inTransitBaseQty: number;
  dispositionedDamagedBaseQty: number;
  dispositionedRejectedBaseQty: number;
  dispositionedMissingBaseQty: number;
  openDiscrepancyBaseQty: number;
}

export interface TransitItem {
  consignmentId: string;
  consignmentNo: string;
  status: ConsignmentStatus;
  direction: ConsignmentDirection;
  shipmentId: string | null;
  shipmentNo: string;
  shipmentStatus: ShipmentStatus;
  transportMode: TransportMode;
  transportReference: string | null;
  source: StockTransferLocation;
  destination: StockTransferLocation;
  destinationBranch: StockTransferBranch;
  dispatchedAt: string | null;
  receiptCount: number;
  unpostedReceiptCount: number;
  hasDiscrepancy: boolean;
  lines: TransitLine[];
  /** FI-D55: the carrying vehicle (number, driver, seal). */
  leg?: ConsignmentLeg | null;
  expectedArrivalAt?: string | null;
  arrivedAt?: string | null;
  late?: boolean;
  cratesOut?: number | null;
  cratesBack?: number | null;
  returnOfShipmentNo?: string | null;
}

export interface TransitQuery {
  view: TransitView;
  search?: string;
  /** FI-D55: vehicle number (own fleet or external), contains. */
  vehicle?: string;
  page?: number;
  pageSize?: number;
}

/** Own-fleet vehicle a planner may add to a shipment (GET /shipments/{id}/eligible-vehicles); assignedBranchId null = central. */
export interface ShipmentEligibleVehicle {
  id: string;
  vehicleNumber: string;
  vehicleName: string;
  vehicleType: string;
  assignedBranchId: string | null;
  isActive: boolean;
}

// ---- FI-D55: vehicle trip board (GET /vehicle-trips) ----

export type VehicleTripState = 'OnTrip' | 'Loading' | 'Idle';
export type VehicleLegState = 'Loading' | 'OnTrip' | 'Completed';
export type VehicleTripFilter = 'onTrip' | 'loading' | 'idle';

/** One destination stop of a leg; never quantities summed across products. */
export interface VehicleTripStop {
  consignmentId: string;
  consignmentNo: string;
  status: ConsignmentStatus;
  destination: StockTransferLocation;
  destinationBranch: StockTransferBranch;
  expectedArrivalAt: string | null;
  arrivedAt: string | null;
  late: boolean;
  lineCount: number;
  productCount: number;
  cratesOut?: number | null;
  cratesBack?: number | null;
}

export interface VehicleTrip {
  shipmentVehicleId: string;
  shipmentId: string;
  shipmentNo: string;
  shipmentStatus: ShipmentStatus;
  state: VehicleLegState;
  source: StockTransferLocation;
  driverName: string | null;
  driverPhone: string | null;
  sealNumber: string | null;
  plannedDispatchDate: string | null;
  dispatchedAt: string | null;
  stops: VehicleTripStop[];
  /** FI-D57: set on a return leg - the outbound shipment it rides back on. */
  returnOfShipmentNo?: string | null;
  /** FI-D58: send-back items riding on this (return) trip. */
  sendBackItems?: number;
}

export interface VehicleTripBoardItem {
  key: string;
  vehicleId: string | null;
  vehicleNumber: string;
  vehicleName: string | null;
  vehicleType: string | null;
  external: boolean;
  assignedBranch: StockTransferBranch | null;
  state: VehicleTripState;
  active: VehicleTrip[];
  recent: VehicleTrip[];
  /** FI-D57: the van is on another branch's return leg the reader cannot see (no details). */
  awayOnReturn?: boolean;
}

/** FI-D56: POST /shipments/{id}/allocations/{lineId}/move - quantity in the line's own unit, not loaded yet. */
export interface MoveAllocationRequest {
  shipmentVehicleId: string | null;
  quantity: number;
}

// ---- FI-D58: send back on the van ----

export type SendBackStatus = 'Planned' | 'InTransit' | 'Received' | 'Cancelled';
export type SendBackDirection = 'returning' | 'sending';

export interface SendBackLine {
  id: string;
  consignmentLineId: string;
  productId: string;
  productSku: string | null;
  productName: string | null;
  baseUnitCode: string | null;
  unitCode: string;
  conversionFactorToBase: number;
  bucket: DispositionBucket;
  enteredQty: number;
  baseQty: number;
  receivedBaseQty: number | null;
}

export interface SendBack {
  id: string;
  consignmentId: string;
  consignmentNo: string;
  sequence: number;
  status: SendBackStatus;
  /** returning = the caller reads the warehouse it comes back to (counts it); sending = the branch that sent it. */
  direction: SendBackDirection;
  returnShipmentId: string;
  returnShipmentNo: string;
  vehicleLabel: string | null;
  warehouse: StockTransferLocation;
  branch: StockTransferLocation;
  notes: string | null;
  created: StockTransferActor;
  dispatchedAt: string | null;
  received: StockTransferActor | null;
  cancelled: StockTransferActor | null;
  lines: SendBackLine[];
}

export interface CreateSendBackRequest {
  lines: { consignmentLineId: string; bucket: DispositionBucket; quantity: number }[];
  notes: string | null;
  aiAssistedFields?: AiAssistedFieldRequest[];
}

export interface ReceiveSendBackRequest {
  lines: { sendBackLineId: string; receivedQuantity: number }[];
}
