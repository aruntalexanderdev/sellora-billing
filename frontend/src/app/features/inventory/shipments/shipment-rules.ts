import type { ApiProblem } from '../../../core/auth/auth.models';
import { problemMessage } from '../../../core/http/api-errors';
import { convert, formatQuantity, hasAtMostDecimals, round10 } from '../../../shared/units/unit-conversion';
import type { BadgeTone } from '../../../shared/ui/badge/badge';
import type {
  Consignment, ConsignmentDetailLine, ConsignmentLine, ConsignmentReceipt, ConsignmentReceiptStatus, ConsignmentStatus, DispositionAction, DispositionBucket,
  LoadConsignmentRequest, RecordDispositionRequest, RecordReceiptRequest, ShipmentStatus, StockReservationStatus, TransportMode, TransportVia,
} from './shipments.models';

// ---- Labels ----

export const SHIPMENT_STATUS_LABELS: Record<ShipmentStatus, string> = {
  Draft: 'Draft',
  Loading: 'Loading',
  ReadyToDispatch: 'Ready to dispatch',
  Dispatched: 'Dispatched',
  PartiallyDelivered: 'Partially delivered',
  Delivered: 'Delivered',
  Completed: 'Completed',
  Cancelled: 'Cancelled',
};

export const TRANSPORT_MODE_LABELS: Record<TransportMode, string> = {
  Road: 'Road', Air: 'Air', Sea: 'Sea', Rail: 'Rail', Courier: 'Courier', HandCarry: 'Hand carry',
};

export const TRANSPORT_VIA_LABELS: Record<TransportVia, string> = { OwnFleet: 'Own fleet', ExternalProvider: 'External provider' };

/** FI-D29 per-mode label of the transport reference. */
export const REFERENCE_LABELS: Record<TransportMode, string> = {
  Road: 'Transport reference (optional)',
  Air: 'AWB number',
  Sea: 'Bill of lading',
  Rail: 'Railway receipt',
  Courier: 'Tracking number',
  HandCarry: 'Carrier name',
};

export const REFERENCE_MAX = 100;
export const REASON_MAX = 300;

export const shipmentStatusLabel = (s: ShipmentStatus): string => SHIPMENT_STATUS_LABELS[s] ?? s;
export const modeLabel = (m: TransportMode): string => TRANSPORT_MODE_LABELS[m] ?? m;
export const referenceLabel = (m: TransportMode): string => REFERENCE_LABELS[m] ?? 'Transport reference';

export function shipmentStatusTone(s: ShipmentStatus): BadgeTone {
  switch (s) {
    case 'ReadyToDispatch': case 'Delivered': case 'Completed': return 'good';
    case 'Loading': case 'PartiallyDelivered': return 'warn';
    case 'Dispatched': return 'info';
    case 'Cancelled': return 'bad';
    default: return 'mute';
  }
}

export function consignmentStatusTone(s: ConsignmentStatus): BadgeTone {
  switch (s) {
    case 'Loaded': case 'Received': case 'Reconciled': return 'good';
    case 'PartiallyReceived': return 'warn';
    case 'Cancelled': return 'bad';
    default: return 'info';
  }
}

export function reservationStatusTone(s: StockReservationStatus): BadgeTone {
  return s === 'Active' ? 'info' : s === 'Consumed' ? 'good' : 'mute';
}

// ---- Header validation (mirrors NormalizeHeader on the server) ----

const REFERENCE_REQUIRED_MESSAGES: Record<TransportMode, string> = {
  Road: '',
  Air: 'Enter the air waybill (AWB) number.',
  Sea: 'Enter the bill of lading number.',
  Rail: 'Enter the railway receipt number.',
  Courier: 'Enter the courier tracking number.',
  HandCarry: 'Enter the name of the person carrying the goods.',
};

export const referenceRequired = (mode: TransportMode): boolean => mode !== 'Road';

export function validateReference(mode: TransportMode, reference: string | null | undefined): string | null {
  const text = (reference ?? '').trim();
  if (!text) return referenceRequired(mode) ? REFERENCE_REQUIRED_MESSAGES[mode] : null;
  if (text.length > REFERENCE_MAX) return `Use at most ${REFERENCE_MAX} characters.`;
  return null;
}

export interface HeaderValue {
  mode: TransportMode;
  via: TransportVia;
  providerName: string | null;
  reference: string | null;
}

export type HeaderErrors = Partial<Record<'transportReference' | 'providerName', string>>;

export function validateHeader(v: HeaderValue): HeaderErrors {
  const errors: HeaderErrors = {};
  const ref = validateReference(v.mode, v.reference);
  if (ref) errors.transportReference = ref;
  if (v.via === 'ExternalProvider' && !(v.providerName ?? '').trim()) errors.providerName = "Enter the transport provider's name.";
  return errors;
}

export function isValidReason(reason: string | null | undefined): boolean {
  const t = (reason ?? '').trim();
  return t.length > 0 && t.length <= REASON_MAX;
}

// ---- Status-based enablement (the server stays authoritative) ----

export interface ShipmentCapabilities {
  /** Header, vehicles, allocations and vehicle legs: Draft / Loading with Shipments.Plan. */
  edit: boolean;
  /** Load / unload: Draft / Loading / ReadyToDispatch with Shipments.Load. */
  load: boolean;
  /** Cancel the shipment or a consignment: Draft / Loading / ReadyToDispatch with Shipments.Plan. */
  cancel: boolean;
  /** Dispatch: ReadyToDispatch only, with StockTransfers.Dispatch. Cancel/edit/load vanish once dispatched. */
  dispatch: boolean;
}

export function shipmentCapabilities(status: ShipmentStatus, hasPermission: (code: string) => boolean): ShipmentCapabilities {
  const open = status === 'Draft' || status === 'Loading';
  const live = open || status === 'ReadyToDispatch';
  return {
    edit: open && hasPermission('Shipments.Plan'),
    load: live && hasPermission('Shipments.Load'),
    cancel: live && hasPermission('Shipments.Plan'),
    dispatch: status === 'ReadyToDispatch' && hasPermission('StockTransfers.Dispatch'),
  };
}

export const liveConsignments = (consignments: readonly Consignment[]): Consignment[] =>
  consignments.filter((c) => c.status !== 'Cancelled');

export const activeLines = (c: Consignment): ConsignmentLine[] => c.lines.filter((l) => l.status === 'Active');

/** Own-fleet consignments need a vehicle leg before dispatch (FI-D29). */
export function missingLegs(via: TransportVia, mode: TransportMode, consignments: readonly Consignment[]): Consignment[] {
  if (via !== 'OwnFleet' || mode !== 'Road') return [];
  return liveConsignments(consignments).filter((c) => !c.shipmentVehicleId && activeLines(c).length > 0);
}

// ---- Allocation maths (all conversion goes through unit-conversion.ts) ----

export interface AllocUnit {
  id: string;
  unitCode: string;
  displayName: string;
  decimalPlaces: number;
  conversionFactorToBase: number;
}

export interface AllocationLimits {
  /** Base units still allocatable on the request line (requested - closed - allocated). */
  remainingBase: number;
  /** On hand at the source, base units; null when unknown. */
  availableBase: number | null;
}

/** The binding limit in base units: the smaller of remaining and available. */
export function maxAllocatableBase(l: AllocationLimits): number {
  return Math.max(0, l.availableBase === null ? l.remainingBase : Math.min(l.remainingBase, l.availableBase));
}

/** A base quantity expressed in `unit`, rounded to its decimals; null when it is not exactly representable. */
export function toUnitQty(baseQty: number, unit: Pick<AllocUnit, 'decimalPlaces' | 'conversionFactorToBase'>): number | null {
  const qty = convert(baseQty, 1, unit.conversionFactorToBase);
  return hasAtMostDecimals(qty, unit.decimalPlaces) ? qty : null;
}

/** Largest whole-precision quantity of `unit` that fits within `baseQty` (floored to the unit's decimals). */
export function floorUnitQty(baseQty: number, unit: Pick<AllocUnit, 'decimalPlaces' | 'conversionFactorToBase'>): number {
  const scale = 10 ** unit.decimalPlaces;
  return Math.floor(round10(convert(baseQty, 1, unit.conversionFactorToBase) * scale)) / scale;
}

export function baseOf(qty: number, unit: Pick<AllocUnit, 'conversionFactorToBase'>): number {
  return round10(qty * unit.conversionFactorToBase);
}

/** Validation of a quantity entered to allocate (a positive add) in a unit against the limits. */
export function validateAllocation(qty: number | null, unit: AllocUnit | null, limits: AllocationLimits): string | null {
  if (!unit) return 'Select a unit.';
  if (qty === null || !Number.isFinite(qty) || qty <= 0) return 'Enter a quantity greater than zero.';
  if (!hasAtMostDecimals(qty, unit.decimalPlaces)) {
    return unit.decimalPlaces === 0 ? `${unit.displayName} takes whole numbers only.` : `${unit.displayName} allows at most ${unit.decimalPlaces} decimal places.`;
  }
  const base = baseOf(qty, unit);
  if (base > limits.remainingBase) return `Only ${formatQuantity(limits.remainingBase, 3)} remains to be allocated on this request line (base units).`;
  if (limits.availableBase !== null && base > limits.availableBase) return `Only ${formatQuantity(Math.max(0, limits.availableBase), 3)} is available at the source (base units).`;
  return null;
}

/** New TOTAL for an allocation (unit fixed, 0 = remove): must respect decimals, loaded qty and the extra the limits allow. */
export function validateAllocationTotal(total: number | null, line: ConsignmentLine, decimalPlaces: number, extraAllowedBase: number): string | null {
  if (total === null || !Number.isFinite(total) || total < 0) return 'Enter 0 or more.';
  if (!hasAtMostDecimals(total, decimalPlaces)) return decimalPlaces === 0 ? 'Whole numbers only.' : `At most ${decimalPlaces} decimal places.`;
  const base = round10(total * line.conversionFactorToBase);
  if (total > 0 && base < line.loadedBaseQty) return `${formatQuantity(line.loadedQty, 0)} ${line.unitCode} is already loaded; unload before reducing below it.`;
  if (total === 0 && line.loadedBaseQty > 0) return 'Unload this line before removing the allocation.';
  if (base - line.allocatedBaseQty > extraAllowedBase) return 'More than the remaining or available quantity allows.';
  return null;
}

// ---- Load dialog ----

export interface LoadRow {
  lineId: string;
  allocatedQty: number;
  loadedQty: number | null;
  decimalPlaces: number;
}

export interface LoadErrors {
  rows: Record<number, string>;
  form: string | null;
}

/** Loaded quantity per line: 0 <= loaded <= allocated, within the unit's decimals. Lowering a previously loaded line is an unload. */
export function validateLoad(rows: readonly LoadRow[]): LoadErrors {
  const out: LoadErrors = { rows: {}, form: null };
  rows.forEach((r, i) => {
    if (r.loadedQty === null || !Number.isFinite(r.loadedQty)) out.rows[i] = 'Enter the loaded quantity (0 = nothing loaded).';
    else if (r.loadedQty < 0) out.rows[i] = 'Loaded quantity cannot be negative.';
    else if (!hasAtMostDecimals(r.loadedQty, r.decimalPlaces)) out.rows[i] = r.decimalPlaces === 0 ? 'Whole numbers only.' : `At most ${r.decimalPlaces} decimal places.`;
    else if (r.loadedQty > r.allocatedQty) out.rows[i] = `Cannot load more than was allocated (${formatQuantity(r.allocatedQty, 0)}).`;
  });
  if (rows.length === 0) out.form = 'This consignment has no active lines to load.';
  return out;
}

export const hasLoadErrors = (e: LoadErrors): boolean => Object.keys(e.rows).length > 0 || e.form !== null;

export function buildLoadRequest(rows: readonly LoadRow[]): LoadConsignmentRequest {
  return { lines: rows.map((r) => ({ consignmentLineId: r.lineId, loadedQuantity: r.loadedQty! })) };
}

/** Maps a load 400 (`lines[i].loadedQuantity`, `status`, ...) onto dialog rows / banner. */
export function mapLoadProblem(problem: ApiProblem | null | undefined): LoadErrors {
  const out: LoadErrors = { rows: {}, form: null };
  const entries = Object.entries(problem?.errors ?? {});
  if (entries.length === 0) {
    out.form = problemMessage(problem);
    return out;
  }
  const banner: string[] = [];
  for (const [field, messages] of entries) {
    const m = /lines\[(\d+)\]/i.exec(field);
    const text = messages.join(' ');
    if (m) out.rows[Number(m[1])] = text;
    else banner.push(text);
  }
  if (banner.length > 0) out.form = banner.join(' ');
  return out;
}

// ---- Server problem -> one message (planner actions) ----

/** Field keys the shipment API raises on planner actions (ShipmentService). */
const PLANNER_KEYS = [
  'status', 'transportReference', 'transportMode', 'transportVia', 'providerName', 'vehicleId', 'externalVehicleNumber', 'shipmentVehicleId',
  'stockTransferLineId', 'productUnitId', 'quantity', 'consignmentId', 'consignmentLineId', 'lines', 'reason', 'IdempotencyKey', 'notes', 'sourceLocationId',
];

/** All field messages of a 400 as one text (known keys first), or the generic problem message. */
export function plannerProblemMessage(problem: ApiProblem | null | undefined): string {
  const entries = Object.entries(problem?.errors ?? {});
  if (entries.length === 0) return problemMessage(problem);
  const rank = (f: string) => {
    const i = PLANNER_KEYS.findIndex((k) => k.toLowerCase() === f.toLowerCase().replace(/\[\d+\].*$/, ''));
    return i < 0 ? PLANNER_KEYS.length : i;
  };
  return [...entries].sort((a, b) => rank(a[0]) - rank(b[0])).flatMap(([, m]) => m).join(' ');
}

/** Server error for one control key (case-insensitive), joined; null if absent. */
export function problemFor(problem: ApiProblem | null | undefined, key: string): string | null {
  const hit = Object.entries(problem?.errors ?? {}).filter(([f]) => f.toLowerCase() === key.toLowerCase()).flatMap(([, m]) => m);
  return hit.length > 0 ? hit.join(' ') : null;
}

// ---- Vehicles ----

export interface VehicleLike {
  id: string;
  vehicleNumber: string;
  vehicleName: string;
  assignedBranchId: string | null;
  isActive: boolean;
}

/** Own-fleet picker: active vehicles that are central or assigned to the source branch, minus those already on the shipment. */
export function eligibleVehicles<T extends VehicleLike>(vehicles: readonly T[], sourceBranchId: string | null, onShipment: readonly (string | null)[]): T[] {
  return vehicles.filter((v) => v.isActive && (v.assignedBranchId === null || v.assignedBranchId === sourceBranchId) && !onShipment.includes(v.id));
}

/**
 * Why the own-fleet picker is empty (null when it is not). The rule itself (FI-D29) stays: a shipment uses central vehicles or vehicles
 * assigned to its source branch, so a company-level source (central warehouse) can only use central vehicles.
 */
export function noVehiclesHint(
  shipment: { branch: { id: string | null; name: string | null; code: string | null }; source: { name: string | null; code: string | null } },
  eligibleCount: number,
  availableCount: number,
): string | null {
  if (eligibleCount > 0) return null;
  if (availableCount > 0) return 'Every available vehicle is already on this shipment.';
  const fix = 'make a vehicle central in Company → Vehicles, or edit the header to use an external carrier.';
  if (!shipment.branch.id) {
    const source = shipment.source.name || shipment.source.code || 'this company-level location';
    return `Only central vehicles (not assigned to a branch) can carry shipments from ${source}. No active central vehicle is available: ${fix}`;
  }
  const branch = shipment.branch.name || shipment.branch.code || 'this branch';
  return `No active vehicle is central or assigned to ${branch}. Assign one to ${branch}, or ${fix}`;
}

export function vehicleLabel(v: { vehicleId: string | null; vehicleNumber: string | null; vehicleName: string | null; externalVehicleNumber: string | null; externalDescription: string | null }): string {
  if (v.vehicleId) return [v.vehicleNumber, v.vehicleName].filter(Boolean).join(' – ') || 'Vehicle';
  return [v.externalVehicleNumber, v.externalDescription].filter(Boolean).join(' – ') || 'External vehicle';
}

// ---- Request-line limits ----

/** Base units of a request line that can still be allocated: Requested - Closed - Allocated (allocated includes dispatched). */
export function requestRemainingBase(l: { requestedBaseQty: number; closedBaseQty: number; allocatedBaseQty: number }): number {
  return Math.max(0, round10(l.requestedBaseQty - l.closedBaseQty - l.allocatedBaseQty));
}

export interface LimitsView {
  requested: string;
  remaining: string;
  available: string;
}

/** Requested / remaining / available shown in the selected unit; falls back to base units when not exactly representable. */
export function limitsView(
  requestedBase: number, limits: AllocationLimits, unit: AllocUnit | null, baseUnitCode: string | null, baseDecimals = 3,
): LimitsView {
  const show = (base: number): string => {
    const asUnit = unit && unit.conversionFactorToBase !== 1 ? toUnitQty(base, unit) : null;
    const baseText = `${formatQuantity(base, baseDecimals)} ${baseUnitCode ?? ''}`.trim();
    return asUnit === null || !unit || unit.conversionFactorToBase === 1 ? baseText : `${formatQuantity(asUnit, unit.decimalPlaces)} ${unit.unitCode} (${baseText})`;
  };
  return {
    requested: show(requestedBase),
    remaining: show(limits.remainingBase),
    available: limits.availableBase === null ? 'unknown' : show(Math.max(0, limits.availableBase)),
  };
}

// ---- Receiving (Phase 05, FI-D35) ----

/** Receiving is possible while goods are in transit or partly received. */
export const isReceivable = (status: ConsignmentStatus): boolean => status === 'InTransit' || status === 'PartiallyReceived';

export function canReceive(status: ConsignmentStatus, hasPermission: (code: string) => boolean): boolean {
  return isReceivable(status) && hasPermission('StockTransfers.Receive');
}

/** Dispatched minus every quantity already accounted (accepted + damaged + rejected + missing), base units. */
export function remainingToAccountBase(l: Pick<ConsignmentDetailLine, 'dispatchedBaseQty' | 'acceptedBaseQty' | 'damagedBaseQty' | 'rejectedBaseQty' | 'missingBaseQty'>): number {
  return Math.max(0, round10(l.dispatchedBaseQty - l.acceptedBaseQty - l.damagedBaseQty - l.rejectedBaseQty - l.missingBaseQty));
}

/** Dispatched minus posted minus dispositioned: still physically in Transit (damaged / rejected / missing not yet resolved). Matches the API's InTransitBaseQty. */
export const inTransitBase = (
  l: Pick<ConsignmentDetailLine, 'dispatchedBaseQty' | 'postedBaseQty' | 'dispositionedDamagedBaseQty' | 'dispositionedRejectedBaseQty' | 'dispositionedMissingBaseQty'>,
): number =>
  Math.max(0, round10(l.dispatchedBaseQty - l.postedBaseQty - l.dispositionedDamagedBaseQty - l.dispositionedRejectedBaseQty - l.dispositionedMissingBaseQty));

export type ReceiptField = 'accepted' | 'damaged' | 'rejected' | 'missing';
export const RECEIPT_FIELDS: readonly ReceiptField[] = ['accepted', 'damaged', 'rejected', 'missing'];

export interface ReceiptRow {
  lineId: string;
  unitCode: string;
  /** conversionFactorToBase of the consignment line. */
  factor: number;
  decimalPlaces: number;
  /** Base units that may still be accounted for on this line. */
  remainingBase: number;
  accepted: number | null;
  damaged: number | null;
  rejected: number | null;
  missing: number | null;
}

const rowTotal = (r: ReceiptRow): number => RECEIPT_FIELDS.reduce((sum, f) => sum + (r[f] ?? 0), 0);

/** Remaining quantity of the row expressed in the line's unit (for hints). */
export const remainingInUnit = (r: Pick<ReceiptRow, 'remainingBase' | 'factor'>): number => convert(r.remainingBase, 1, r.factor);

/** Each quantity >= 0 within the unit's decimals; accepted + damaged + rejected + missing <= remaining; at least one quantity overall. */
export function validateReceipt(rows: readonly ReceiptRow[]): LoadErrors {
  const out: LoadErrors = { rows: {}, form: null };
  rows.forEach((r, i) => {
    const values = RECEIPT_FIELDS.map((f) => r[f]);
    if (values.some((v) => v !== null && (!Number.isFinite(v) || v < 0))) out.rows[i] = 'Quantities cannot be negative.';
    else if (values.some((v) => v !== null && !hasAtMostDecimals(v, r.decimalPlaces))) out.rows[i] = r.decimalPlaces === 0 ? 'Whole numbers only.' : `At most ${r.decimalPlaces} decimal places.`;
    else if (baseOf(rowTotal(r), { conversionFactorToBase: r.factor }) > r.remainingBase) {
      out.rows[i] = `Accepted + damaged + rejected + missing is more than the ${formatQuantity(remainingInUnit(r), r.decimalPlaces)} ${r.unitCode} still to account for.`;
    }
  });
  if (rows.length === 0) out.form = 'Nothing is left to receive on this consignment.';
  else if (Object.keys(out.rows).length === 0 && !rows.some((r) => rowTotal(r) > 0)) out.form = 'Enter at least one quantity.';
  return out;
}

export function buildReceiptRequest(rows: readonly ReceiptRow[], notes: string | null): RecordReceiptRequest {
  const text = (notes ?? '').trim();
  return {
    lines: rows
      .filter((r) => rowTotal(r) > 0)
      .map((r) => ({ consignmentLineId: r.lineId, acceptedQuantity: r.accepted ?? 0, damagedQuantity: r.damaged ?? 0, rejectedQuantity: r.rejected ?? 0, missingQuantity: r.missing ?? 0 })),
    ...(text ? { notes: text } : {}),
  };
}

/** `lines[i]` errors (index of the SUBMITTED, filtered lines) mapped back onto dialog rows. */
export function mapReceiptProblem(problem: ApiProblem | null | undefined, rows: readonly ReceiptRow[]): LoadErrors {
  const raw = mapLoadProblem(problem);
  const sent = rows.map((r, i) => ({ r, i })).filter((x) => rowTotal(x.r) > 0).map((x) => x.i);
  const mapped: LoadErrors = { rows: {}, form: raw.form };
  for (const [k, v] of Object.entries(raw.rows)) mapped.rows[sent[Number(k)] ?? Number(k)] = v;
  return mapped;
}

export const RECEIPT_SHORTFALL_NOTE =
  'Damaged, rejected and missing quantities are recorded but stay in transit (never sellable) until they are resolved. Only accepted quantity reaches stock when the receipt is posted.';

// ---- Receipt policy gating (Phase 06, FI-D39). The server stays authoritative; this only decides what to offer. ----

export const RECEIPT_STATUS_LABELS: Record<ConsignmentReceiptStatus, string> = {
  Verified: 'Verified',
  PendingApproval: 'Pending approval',
  RejectedForCorrection: 'Rejected for correction',
  Posted: 'Posted',
};

export function receiptStatusTone(s: ConsignmentReceiptStatus): BadgeTone {
  switch (s) {
    case 'Posted': return 'good';
    case 'RejectedForCorrection': return 'bad';
    default: return 'warn';
  }
}

export const isUnpostedReceipt = (r: Pick<ConsignmentReceipt, 'status'>): boolean => r.status === 'Verified' || r.status === 'PendingApproval';

/** hidden = not offered; blocked = shown disabled with `reason`; enabled = offered. */
export interface ReceiptActionState {
  state: 'hidden' | 'blocked' | 'enabled';
  reason: string | null;
}

export interface ReceiptActions {
  post: ReceiptActionState;
  approve: ReceiptActionState;
  reject: ReceiptActionState;
}

export const SEPARATION_POST_REASON = 'Separation of duties: the person who recorded this receipt cannot post it.';
export const SEPARATION_APPROVE_REASON = 'Separation of duties: the person who recorded this receipt cannot approve it.';

const HIDDEN: ReceiptActionState = { state: 'hidden', reason: null };
const ENABLED: ReceiptActionState = { state: 'enabled', reason: null };

/**
 * Post: Verified (Direct policy) + StockTransfers.Receive. Approve: PendingApproval + StockTransfers.ApproveReceipt.
 * Reject: any unposted receipt, permission follows the receipt's snapshotted policy (Direct = Receive, Supervisor = ApproveReceipt).
 * Separation of duties (snapshotted on the receipt) blocks post / approve for the user who recorded it.
 */
export function receiptActions(r: ConsignmentReceipt, hasPermission: (code: string) => boolean, currentUserId: string | null): ReceiptActions {
  const recorder = r.requireSeparation && !!currentUserId && r.verified.userId === currentUserId;
  const post: ReceiptActionState = r.status === 'Verified' && hasPermission('StockTransfers.Receive')
    ? (recorder ? { state: 'blocked', reason: SEPARATION_POST_REASON } : ENABLED) : HIDDEN;
  const approve: ReceiptActionState = r.status === 'PendingApproval' && hasPermission('StockTransfers.ApproveReceipt')
    ? (recorder ? { state: 'blocked', reason: SEPARATION_APPROVE_REASON } : ENABLED) : HIDDEN;
  const rejectPermission = r.policyMode === 'SupervisorApproval' ? 'StockTransfers.ApproveReceipt' : 'StockTransfers.Receive';
  const reject: ReceiptActionState = isUnpostedReceipt(r) && hasPermission(rejectPermission) ? ENABLED : HIDDEN;
  return { post, approve, reject };
}

export const RECEIPT_REJECT_REASON_MAX = 500;

export function validateRejectReason(reason: string | null | undefined): string | null {
  const t = (reason ?? '').trim();
  if (!t) return 'Enter a reason.';
  if (t.length > RECEIPT_REJECT_REASON_MAX) return `Use at most ${RECEIPT_REJECT_REASON_MAX} characters.`;
  return null;
}

// ---- Dispositions (Phase 06, FI-D40) ----

export const DISPOSITION_BUCKETS: readonly DispositionBucket[] = ['Damaged', 'Rejected', 'Missing'];
export const DISPOSITION_ACTIONS: readonly DispositionAction[] = ['WriteOff', 'ReturnToSource', 'AcceptToDestination'];
export const DISPOSITION_ACTION_LABELS: Record<DispositionAction, string> = {
  WriteOff: 'Write off',
  ReturnToSource: 'Return to source',
  AcceptToDestination: 'Accept to destination',
};
export const DISPOSITION_REASON_MAX = 500;
export const DISPOSITION_NOTE =
  'Only quantity from posted receipts can be resolved. Record and post a receipt first for anything still unverified (for example as missing).';

type LineQty = Pick<ConsignmentDetailLine,
  'damagedBaseQty' | 'rejectedBaseQty' | 'missingBaseQty' | 'dispositionedDamagedBaseQty' | 'dispositionedRejectedBaseQty' | 'dispositionedMissingBaseQty'>;

export const bucketBase = (l: LineQty, b: DispositionBucket): number =>
  b === 'Damaged' ? l.damagedBaseQty : b === 'Rejected' ? l.rejectedBaseQty : l.missingBaseQty;
export const bucketDispositionedBase = (l: LineQty, b: DispositionBucket): number =>
  b === 'Damaged' ? l.dispositionedDamagedBaseQty : b === 'Rejected' ? l.dispositionedRejectedBaseQty : l.dispositionedMissingBaseQty;
export const bucketOpenBase = (l: LineQty, b: DispositionBucket): number => Math.max(0, round10(bucketBase(l, b) - bucketDispositionedBase(l, b)));

/** Base quantity of a bucket on POSTED receipts for one line (only this is dispositionable). */
export function postedBucketBase(receipts: readonly ConsignmentReceipt[], lineId: string, b: DispositionBucket): number {
  let sum = 0;
  for (const r of receipts) {
    if (r.status !== 'Posted') continue;
    for (const l of r.lines) {
      if (l.consignmentLineId === lineId) sum += b === 'Damaged' ? l.damagedBaseQty : b === 'Rejected' ? l.rejectedBaseQty : l.missingBaseQty;
    }
  }
  return round10(sum);
}

/** Open and posted: what a disposition may still take for one line and bucket, base units. */
/** FI-D58: base quantity of a bucket earmarked by a live send-back. */
export const sendBackPendingBase = (l: { sendBackPendingDamagedBaseQty?: number; sendBackPendingRejectedBaseQty?: number }, b: DispositionBucket): number =>
  b === 'Damaged' ? (l.sendBackPendingDamagedBaseQty ?? 0) : b === 'Rejected' ? (l.sendBackPendingRejectedBaseQty ?? 0) : 0;

/** Posted minus already dispositioned minus earmarked for a send-back (FI-D58): what Resolve or another send-back may still take. */
export const dispositionableBase = (l: LineQty & { id: string; sendBackPendingDamagedBaseQty?: number; sendBackPendingRejectedBaseQty?: number },
  receipts: readonly ConsignmentReceipt[], b: DispositionBucket): number =>
  Math.max(0, round10(postedBucketBase(receipts, l.id, b) - bucketDispositionedBase(l, b) - sendBackPendingBase(l, b)));

export interface DispositionRow {
  lineId: string;
  bucket: DispositionBucket;
  unitCode: string;
  /** conversionFactorToBase of the consignment line. */
  factor: number;
  decimalPlaces: number;
  /** Base units that may still be dispositioned in this bucket (posted minus already dispositioned). */
  openBase: number;
  action: DispositionAction;
  quantity: number | null;
}

export const dispositionOpenInUnit = (r: Pick<DispositionRow, 'openBase' | 'factor'>): number => convert(r.openBase, 1, r.factor);

/** Rows with a quantity > 0 are submitted; each must be within the unit's decimals and <= the open bucket quantity; a reason is required. */
export function validateDisposition(rows: readonly DispositionRow[], reason: string | null | undefined): LoadErrors {
  const out: LoadErrors = { rows: {}, form: null };
  rows.forEach((r, i) => {
    const q = r.quantity;
    if (q === null) return;
    if (!Number.isFinite(q) || q < 0) out.rows[i] = 'Quantity cannot be negative.';
    else if (!hasAtMostDecimals(q, r.decimalPlaces)) out.rows[i] = r.decimalPlaces === 0 ? 'Whole numbers only.' : `At most ${r.decimalPlaces} decimal places.`;
    else if (baseOf(q, { conversionFactorToBase: r.factor }) > r.openBase) {
      out.rows[i] = `More than the ${formatQuantity(dispositionOpenInUnit(r), r.decimalPlaces)} ${r.unitCode} ${r.bucket.toLowerCase()} still open to resolve.`;
    }
  });
  const reasonText = (reason ?? '').trim();
  if (rows.length === 0) out.form = 'Nothing posted is open to resolve.';
  else if (!reasonText) out.form = 'Enter a reason.';
  else if (reasonText.length > DISPOSITION_REASON_MAX) out.form = `Use at most ${DISPOSITION_REASON_MAX} characters for the reason.`;
  else if (Object.keys(out.rows).length === 0 && !rows.some((r) => (r.quantity ?? 0) > 0)) out.form = 'Enter at least one quantity.';
  return out;
}

export function buildDispositionRequest(rows: readonly DispositionRow[], reason: string): RecordDispositionRequest {
  return {
    reason: reason.trim(),
    lines: rows.filter((r) => (r.quantity ?? 0) > 0).map((r) => ({ consignmentLineId: r.lineId, bucket: r.bucket, action: r.action, quantity: r.quantity! })),
  };
}

/** `lines[i]` errors (index of the SUBMITTED lines) mapped back onto dialog rows. */
export function mapDispositionProblem(problem: ApiProblem | null | undefined, rows: readonly DispositionRow[]): LoadErrors {
  const raw = mapLoadProblem(problem);
  const sent = rows.map((r, i) => ({ r, i })).filter((x) => (x.r.quantity ?? 0) > 0).map((x) => x.i);
  const mapped: LoadErrors = { rows: {}, form: raw.form };
  for (const [k, v] of Object.entries(raw.rows)) mapped.rows[sent[Number(k)] ?? Number(k)] = v;
  return mapped;
}

/** Posted damaged / rejected / missing quantity still open to a disposition on any line (unposted receipt quantity does not count). */
export const hasDispositionable = (lines: readonly (LineQty & { id: string })[], receipts: readonly ConsignmentReceipt[]): boolean =>
  lines.some((l) => DISPOSITION_BUCKETS.some((b) => dispositionableBase(l, receipts, b) > 0));

/**
 * Resolve is offered only with COMPANY-LEVEL StockTransfers.Resolve (FI-D40; a branch-level grant gets 404 from the API)
 * and only while some posted quantity is still open to a disposition.
 */
export const canResolve = (hasDispositionableQty: boolean, hasCompanyPermission: (code: string) => boolean): boolean =>
  hasDispositionableQty && hasCompanyPermission('StockTransfers.Resolve');

// ---- FI-D53..D55: arrival, expected arrival, vehicle tracking ----

/** "2026-11-30 07:59" from an ISO timestamp, like the rest of the shipment screens; '—' when absent. */
export function shortDateTime(iso: string | null | undefined): string {
  return iso ? iso.slice(0, 16).replace('T', ' ') : '—';
}

/**
 * "Mark arrived": the consignment is InTransit, not yet arrived, and the caller can receive at its destination - an incoming reader with
 * StockTransfers.Receive, or a company-level Receive holder (who reads it as outgoing). The server re-checks the destination (404 otherwise).
 */
export function canMarkArrived(
  c: { status: ConsignmentStatus; direction: 'incoming' | 'outgoing'; arrivedAt: string | null | undefined },
  hasPermission: (code: string) => boolean,
  companyLevel: (code: string) => boolean,
): boolean {
  if (c.status !== 'InTransit' || c.arrivedAt) return false;
  return c.direction === 'incoming' ? hasPermission('StockTransfers.Receive') : companyLevel('StockTransfers.Receive');
}

/** The expected arrival can change until the consignment has arrived (also while in transit, to report a delay). */
export function canChangeExpectedArrival(c: { status: ConsignmentStatus; arrived?: unknown | null }): boolean {
  return (c.status === 'Planned' || c.status === 'Loaded' || c.status === 'InTransit') && !c.arrived;
}

/** Leg driver / seal are editable until dispatch. */
export function canEditLeg(status: ShipmentStatus): boolean {
  return status === 'Draft' || status === 'Loading' || status === 'ReadyToDispatch';
}

/** Arrival badge for a consignment row: Arrived / Late / null (nothing to show). */
export function arrivalBadge(c: { arrivedAt?: string | null; late?: boolean }): { text: string; tone: BadgeTone } | null {
  if (c.arrivedAt) return { text: 'Arrived', tone: 'good' };
  if (c.late) return { text: 'Late', tone: 'bad' };
  return null;
}

/** "local datetime" input value (yyyy-MM-ddTHH:mm, the user's clock) from an ISO timestamp, and back to ISO (UTC). */
export function toLocalInput(iso: string | null | undefined): string {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

export function fromLocalInput(value: string): string | null {
  if (!value) return null;
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? null : d.toISOString();
}

export const VEHICLE_TRIP_STATE_LABELS: Record<'OnTrip' | 'Loading' | 'Idle' | 'Completed', string> = {
  OnTrip: 'On the road', Loading: 'Loading', Idle: 'Idle', Completed: 'Completed',
};

export function vehicleTripStateTone(state: 'OnTrip' | 'Loading' | 'Idle' | 'Completed'): BadgeTone {
  switch (state) {
    case 'OnTrip': return 'info';
    case 'Loading': return 'warn';
    case 'Completed': return 'good';
    default: return 'mute';
  }
}

// ---- FI-D56: one consignment per vehicle ----

/** The vehicle an allocation goes onto by default: the only vehicle of the shipment, else none (the destination's unassigned consignment). */
export function defaultAllocationLeg(vehicles: readonly { id: string }[]): string | null {
  return vehicles.length === 1 ? vehicles[0].id : null;
}

/** Live consignments grouped by vehicle leg in leg order, the unassigned group last (only when it has consignments). */
export function consignmentsByLeg<C extends { shipmentVehicleId: string | null }, V extends { id: string; sequence: number }>(
  consignments: readonly C[], vehicles: readonly V[],
): { leg: V | null; consignments: C[] }[] {
  const groups: { leg: V | null; consignments: C[] }[] = [...vehicles].sort((a, b) => a.sequence - b.sequence)
    .map((leg) => ({ leg, consignments: consignments.filter((c) => c.shipmentVehicleId === leg.id) }));
  const unassigned = consignments.filter((c) => !c.shipmentVehicleId || !vehicles.some((v) => v.id === c.shipmentVehicleId));
  if (unassigned.length > 0) groups.push({ leg: null, consignments: unassigned });
  return groups;
}

/** Why a leg cannot take a consignment (another live consignment of the same destination already rides it), or null when it can. */
export function legClash<C extends { id: string; consignmentNo: string; status: ConsignmentStatus; destination: { id: string }; shipmentVehicleId: string | null }>(
  consignment: C, legId: string | null, all: readonly C[],
): string | null {
  if (legId === consignment.shipmentVehicleId) return null;
  const other = all.find((c) => c.id !== consignment.id && c.status !== 'Cancelled' && c.destination.id === consignment.destination.id && c.shipmentVehicleId === legId);
  return other ? `${other.consignmentNo} already goes to this destination ${legId ? 'on this vehicle' : 'without a vehicle'}` : null;
}

/** Move quantity (line unit): positive, within the unloaded part, and within the unit's decimals. */
export function validateMove(qty: number | null, line: { allocatedBaseQty: number; loadedBaseQty: number; conversionFactorToBase: number }, decimals: number): string | null {
  if (qty === null || !Number.isFinite(qty) || qty <= 0) return 'Enter a quantity greater than zero.';
  if (!hasAtMostDecimals(qty, decimals)) return decimals === 0 ? 'Use a whole number.' : `Use at most ${decimals} decimal places.`;
  const movable = round10((line.allocatedBaseQty - line.loadedBaseQty) / line.conversionFactorToBase);
  if (qty > movable) return line.loadedBaseQty > 0 ? `Only ${movable} is not loaded yet; unload before moving more.` : `Only ${movable} is allocated on this line.`;
  return null;
}

// ---- FI-D57: return leg and crates ----

/** "Load return on this van": an arrived consignment with a vehicle, for a planner (the server checks the destination fit). */
export function canLoadReturn(c: { arrived?: unknown | null; leg?: unknown | null; status: ConsignmentStatus }, hasPermission: (code: string) => boolean): boolean {
  return !!c.arrived && !!c.leg && c.status !== 'Cancelled' && hasPermission('Shipments.Plan');
}

/** Crates summary "out 10 · back 8 · short 2"; null when nothing was recorded. */
export function cratesSummary(c: { cratesOut?: number | null; cratesBack?: number | null }): string | null {
  const out = c.cratesOut ?? null;
  const back = c.cratesBack ?? null;
  if (out === null && back === null) return null;
  const parts = [`out ${out ?? '—'}`, `back ${back ?? '—'}`];
  if (out !== null && back !== null && out !== back) parts.push(out > back ? `short ${out - back}` : `extra ${back - out}`);
  return parts.join(' · ');
}

/** Crate count input: empty clears, else a whole number >= 0. */
export function parseCrates(raw: string): { value: number | null; error: string | null } {
  const t = raw.trim();
  if (t === '') return { value: null, error: null };
  const n = Number(t);
  if (!Number.isInteger(n) || n < 0) return { value: null, error: 'Enter a whole number of crates (0 or more).' };
  return { value: n, error: null };
}

// ---- FI-D58: send back on the van ----

export const SEND_BACK_BUCKETS: readonly DispositionBucket[] = ['Damaged', 'Rejected'];

export const SEND_BACK_STATUS_LABELS: Record<'Planned' | 'InTransit' | 'Received' | 'Cancelled', string> = {
  Planned: 'Waiting for the van', InTransit: 'On the van', Received: 'Counted at the warehouse', Cancelled: 'Cancelled',
};

export function sendBackStatusTone(s: 'Planned' | 'InTransit' | 'Received' | 'Cancelled'): BadgeTone {
  switch (s) {
    case 'Planned': return 'warn';
    case 'InTransit': return 'info';
    case 'Received': return 'good';
    default: return 'mute';
  }
}

/** "Send back on this van": the destination's receiver, a consignment with a vehicle and posted, still-open damaged / rejected goods. */
export function canSendBack(
  c: { direction: 'incoming' | 'outgoing'; leg?: unknown | null; status: ConsignmentStatus },
  openBase: number, hasPermission: (code: string) => boolean,
): boolean {
  return c.direction === 'incoming' && !!c.leg && openBase > 0 && hasPermission('StockTransfers.Receive')
    && (c.status === 'InTransit' || c.status === 'PartiallyReceived' || c.status === 'Received');
}

/** Send-back / count quantity in the line's unit: > 0 (or >= 0 when counting), within the unit's decimals, at most the given maximum (line unit). */
export function validateSendBackQty(qty: number | null, maxInUnit: number, decimals: number, allowZero = false): string | null {
  if (qty === null || !Number.isFinite(qty) || qty < 0 || (!allowZero && qty === 0)) return allowZero ? 'Enter 0 or more.' : 'Enter a quantity greater than zero.';
  if (!hasAtMostDecimals(qty, decimals)) return decimals === 0 ? 'Use a whole number.' : `Use at most ${decimals} decimal places.`;
  if (qty > round10(maxInUnit)) return `At most ${round10(maxInUnit)}.`;
  return null;
}
