import type { ApiProblem } from '../../../core/auth/auth.models';
import { problemMessage } from '../../../core/http/api-errors';
import { IdempotentSubmission } from '../../../core/idempotency';
import { convert, formatQuantity, hasAtMostDecimals, round10 } from '../../../shared/units/unit-conversion';
import { STOCK_TRANSFER_STATUS_LABELS } from './stock-transfers.models';
import type {
  ReceiveStockTransferRequest,
  ResolveStockTransferRequest,
  StockTransferLine,
  StockTransferResolution,
  StockTransferStatus, ApproveStockTransferRequest } from './stock-transfers.models';

/** Phase 9 D2 state machine + D8 permissions, as the UI needs them (the server stays authoritative). */
export type TransferAction = 'edit' | 'submit' | 'requesterApprove' | 'requesterReject' | 'approve' | 'reject' | 'cancel' | 'receive' | 'resolve' | 'close';

const ACTION_PERMISSION: Record<TransferAction, string> = {
  edit: 'StockTransfers.Create',
  submit: 'StockTransfers.Create',
  requesterApprove: 'StockTransfers.ApproveRequest',
  requesterReject: 'StockTransfers.ApproveRequest',
  approve: 'StockTransfers.Approve',
  reject: 'StockTransfers.Approve',
  cancel: 'StockTransfers.Cancel',
  receive: 'StockTransfers.Receive',
  resolve: 'StockTransfers.Resolve',
  close: 'StockTransfers.Approve',
};

const ACTION_STATUSES: Record<TransferAction, readonly StockTransferStatus[]> = {
  edit: ['Draft'],
  submit: ['Draft'],
  requesterApprove: ['AwaitingRequesterApproval'],
  requesterReject: ['AwaitingRequesterApproval'],
  approve: ['Requested'],
  reject: ['Requested'],
  cancel: ['Draft', 'AwaitingRequesterApproval', 'Requested', 'Approved'],
  receive: ['Dispatched', 'PartiallyReceived'],
  resolve: ['Dispatched', 'PartiallyReceived'],
  close: ['Approved', 'PartiallyFulfilled'],
};

export const ACTION_ORDER: readonly TransferAction[] = ['edit', 'submit', 'requesterApprove', 'requesterReject', 'approve', 'reject', 'receive', 'resolve', 'close', 'cancel'];

export function hasOutstanding(lines: readonly Pick<StockTransferLine, 'outstandingBaseQty'>[]): boolean {
  return lines.some((l) => l.outstandingBaseQty > 0);
}

/** Decisions taken by the source branch (FI-D26): offered only where the server says the active branch fits the source. */
const SOURCE_DECISIONS: readonly TransferAction[] = ['approve', 'reject', 'close'];

/**
 * Actions to offer: permission AND status (receive / resolve additionally need goods still in transit); approve / reject / close also
 * need `canApprove` from the server (absent = not yet known, treated as allowed so older payloads keep working; the server re-checks).
 */
export function availableActions(
  transfer: { status: StockTransferStatus; canApprove?: boolean; canRequesterApprove?: boolean; approvalBlockedForYou?: boolean; lines: readonly Pick<StockTransferLine, 'outstandingBaseQty' | 'dispatchedBaseQty'>[] },
  hasPermission: (code: string) => boolean,
): TransferAction[] {
  return ACTION_ORDER.filter((a) => {
    if (!ACTION_STATUSES[a].includes(transfer.status)) return false;
    if (!hasPermission(ACTION_PERMISSION[a])) return false;
    if (SOURCE_DECISIONS.includes(a) && transfer.canApprove === false) return false;
    // Maker-checker: the creator / submitter of a request under approval separation cannot approve it (reject stays possible).
    if (a === 'approve' && transfer.approvalBlockedForYou === true) return false;
    // FI-D48 level 1: only where the server says the active branch fits the requesting (destination) branch; maker-checker as above.
    if ((a === 'requesterApprove' || a === 'requesterReject') && transfer.canRequesterApprove !== true) return false;
    if (a === 'requesterApprove' && transfer.approvalBlockedForYou === true) return false;
    if ((a === 'receive' || a === 'resolve') && !hasOutstanding(transfer.lines)) return false;
    // Close remaining: PartiallyFulfilled, or Approved with something already dispatched (the server checks allocations).
    if (a === 'close' && transfer.status === 'Approved' && !transfer.lines.some((l) => l.dispatchedBaseQty > 0)) return false;
    return true;
  });
}

export function actionPermission(action: TransferAction): string {
  return ACTION_PERMISSION[action];
}

export function statusLabel(status: StockTransferStatus): string {
  return STOCK_TRANSFER_STATUS_LABELS[status] ?? status;
}

/** Inverse of statusLabel for the list filter dropdown; null when the text is not a status label. */
export function statusFromLabel(label: string): StockTransferStatus | null {
  const hit = (Object.entries(STOCK_TRANSFER_STATUS_LABELS) as [StockTransferStatus, string][]).find(([, l]) => l === label);
  return hit ? hit[0] : null;
}

export const CLOSE_REASON_MAX = 500;

export function validateCloseReason(reason: string | null | undefined): string | null {
  const text = (reason ?? '').trim();
  if (!text) return 'A reason is required.';
  if (text.length > CLOSE_REASON_MAX) return `Reason can be at most ${CLOSE_REASON_MAX} characters.`;
  return null;
}

/** Server 400 on close (keys `reason`, `status`) -> one message; null when the problem has no field errors. */
export function closeProblemMessage(problem: ApiProblem | null | undefined): string | null {
  const errors = problem?.errors ?? {};
  const msgs = ['reason', 'status'].flatMap((k) => Object.entries(errors).filter(([f]) => f.toLowerCase() === k).flatMap(([, m]) => m));
  return msgs.length > 0 ? msgs.join(' ') : null;
}

export function statusTone(status: StockTransferStatus): 'good' | 'warn' | 'bad' | 'info' | 'mute' {
  switch (status) {
    case 'Completed':
    case 'Fulfilled':
      return 'good';
    case 'Rejected':
    case 'Cancelled':
      return 'bad';
    case 'Dispatched':
    case 'PartiallyReceived':
    case 'PartiallyFulfilled':
    case 'Closed':
      return 'warn';
    case 'AwaitingRequesterApproval':
    case 'Requested':
    case 'Approved':
      return 'info';
    default:
      return 'mute';
  }
}

/** Label of a transfer endpoint: "Name (CODE)". */
export function endpointLabel(e: { code: string | null; name: string | null } | null | undefined): string {
  if (!e) return '—';
  if (e.name && e.code) return `${e.name} (${e.code})`;
  return e.name || e.code || '—';
}

// ---- Idempotency ----

export { IdempotentSubmission };

// ---- Shared row maths ----

export interface UnitRef {
  id: string;
  unitCode: string;
  displayName: string;
  decimalPlaces: number;
  conversionFactorToBase: number;
}

const isNum = (v: number | null | undefined): v is number => typeof v === 'number' && Number.isFinite(v);

/** Quantity of `baseQty` expressed in a unit with the given factor, rounded to the unit's decimals; null when not exactly representable. */
export function baseToUnitQty(baseQty: number, unit: Pick<UnitRef, 'decimalPlaces' | 'conversionFactorToBase'>): number | null {
  const qty = round10(convert(baseQty, 1, unit.conversionFactorToBase));
  return hasAtMostDecimals(qty, unit.decimalPlaces) ? qty : null;
}

/** Unit a line was dispatched in (falls back to the request unit before dispatch). */
export function lineUnitId(line: StockTransferLine): string {
  return line.dispatchProductUnitId ?? line.productUnitId;
}

export function formatBase(line: Pick<StockTransferLine, 'baseDecimalPlaces'>, qty: number): string {
  return formatQuantity(qty, line.baseDecimalPlaces ?? 3);
}

/** Zero-or-more quantity entered in `unit` (0 allowed): whole-number / decimal-place checks follow the unit. */
function qtyError(qty: number | null, unit: UnitRef | null, emptyMessage: string): string | null {
  if (!unit) return 'Select a unit.';
  if (!isNum(qty)) return emptyMessage;
  if (qty < 0) return 'Quantity cannot be negative.';
  if (!hasAtMostDecimals(qty, unit.decimalPlaces)) {
    return unit.decimalPlaces === 0 ? `${unit.displayName} takes whole numbers only.` : `${unit.displayName} allows at most ${unit.decimalPlaces} decimal places.`;
  }
  return null;
}

export interface RowErrors {
  /** Per-row messages keyed by row index. */
  rows: Record<number, string>;
  /** Whole-form message, or null. */
  form: string | null;
}

export const hasErrors = (e: RowErrors): boolean => Object.keys(e.rows).length > 0 || e.form !== null;

// ---- Receive ----

export interface ReceiveRow {
  lineId: string;
  unit: UnitRef | null;
  accepted: number | null;
  damaged: number | null;
  outstandingBaseQty: number;
}

/** accepted + damaged <= outstanding (base); excess refused; partial allowed; something must be received. */
export function validateReceive(rows: readonly ReceiveRow[]): RowErrors {
  const errors: RowErrors = { rows: {}, form: null };
  rows.forEach((r, i) => {
    const accepted = r.accepted ?? 0;
    const damaged = r.damaged ?? 0;
    const e = qtyError(r.accepted ?? 0, r.unit, '') ?? qtyError(r.damaged ?? 0, r.unit, '');
    if (e) errors.rows[i] = e;
    else if (r.unit && round10((accepted + damaged) * r.unit.conversionFactorToBase) > r.outstandingBaseQty) {
      errors.rows[i] = 'Accepted + damaged exceeds the outstanding quantity.';
    }
  });
  if (!hasErrors(errors) && !rows.some((r) => (r.accepted ?? 0) > 0 || (r.damaged ?? 0) > 0)) errors.form = 'Enter an accepted or damaged quantity on at least one line.';
  return errors;
}

export function buildReceiveRequest(rows: readonly ReceiveRow[], notes: string | null): ReceiveStockTransferRequest {
  return {
    notes: notes?.trim() ? notes.trim() : null,
    lines: rows.map((r) => ({ lineId: r.lineId, productUnitId: r.unit!.id, acceptedQuantity: r.accepted ?? 0, damagedQuantity: r.damaged ?? 0 })),
  };
}

// ---- Resolve ----

export interface ResolveRow {
  lineId: string;
  action: StockTransferResolution | null;
}

export const RESOLVE_REASON_MAX = 300;

export function validateResolve(rows: readonly ResolveRow[], reason: string | null | undefined): RowErrors {
  const errors: RowErrors = { rows: {}, form: null };
  rows.forEach((r, i) => {
    if (!r.action) errors.rows[i] = 'Choose write-off or return to source.';
  });
  const text = (reason ?? '').trim();
  if (!text) errors.form = 'A reason is required.';
  else if (text.length > RESOLVE_REASON_MAX) errors.form = `Reason can be at most ${RESOLVE_REASON_MAX} characters.`;
  return errors;
}

export function buildResolveRequest(rows: readonly ResolveRow[], reason: string): ResolveStockTransferRequest {
  return { reason: reason.trim(), lines: rows.map((r) => ({ lineId: r.lineId, action: r.action! })) };
}

// ---- Approve (optionally less than requested) ----

export interface ApproveRow {
  lineId: string;
  requestedQty: number;
  /** Raw input in the requested unit; '' or invalid is a row error. */
  quantity: string;
}

export const APPROVE_REASON_MAX = 500;

const parseQty = (raw: string): number | null => {
  const text = raw.trim();
  if (text === '' || !/^\d+(\.\d+)?$/.test(text)) return null;
  return Number(text);
};

export const isReduced = (rows: readonly ApproveRow[]): boolean =>
  rows.some((r) => {
    const q = parseQty(r.quantity);
    return q !== null && q < r.requestedQty;
  });

/** Row: a number 0..requested. Form: not every line at 0 (reject instead); a reason when any line is reduced. Unit decimals are checked by the server. */
export function validateApprove(rows: readonly ApproveRow[], reason: string | null | undefined): RowErrors {
  const errors: RowErrors = { rows: {}, form: null };
  rows.forEach((r, i) => {
    const q = parseQty(r.quantity);
    if (q === null) errors.rows[i] = 'Enter a quantity of 0 or more.';
    else if (q > r.requestedQty) errors.rows[i] = `At most the requested ${r.requestedQty}.`;
  });
  if (Object.keys(errors.rows).length > 0) return errors;
  const text = (reason ?? '').trim();
  if (rows.every((r) => parseQty(r.quantity) === 0)) errors.form = 'Every line is at 0 — reject the request instead.';
  else if (isReduced(rows) && !text) errors.form = 'Give a reason for approving less than requested.';
  else if (text.length > APPROVE_REASON_MAX) errors.form = `Reason can be at most ${APPROVE_REASON_MAX} characters.`;
  return errors;
}

/** Every line is sent (row i = lines[i], so server errors map back to rows); the reason only when something is reduced. */
export function buildApproveRequest(rows: readonly ApproveRow[], reason: string | null | undefined): ApproveStockTransferRequest {
  return {
    lines: rows.map((r) => ({ lineId: r.lineId, quantity: Number(r.quantity.trim()) })),
    reason: isReduced(rows) ? (reason ?? '').trim() : null,
  };
}

// ---- Source availability (FI-D52) ----

/**
 * Read-only hint under a request line. Exact (source-branch / company-level reader): "Available at source: 48 pc = 4 box", plus a warning
 * when less than requested. Otherwise only sufficiency. Whole units only on the right-hand side (never rounds up what is not there).
 */
export function sourceAvailabilityHint(
  line: { status: 'Enough' | 'Partial' | 'None'; availableBaseQty: number | null },
  unit: { unitCode: string; conversionFactorToBase: number; decimalPlaces: number } | null,
  base: { unitCode: string; decimalPlaces: number } | null,
): { text: string; tone: 'good' | 'warn' | 'bad' } {
  const tone = line.status === 'Enough' ? 'good' : line.status === 'Partial' ? 'warn' : 'bad';
  if (line.availableBaseQty === null) {
    const text = line.status === 'Enough' ? '✓ Enough stock at the source'
      : line.status === 'Partial' ? '⚠ Only part of this quantity is available at the source'
        : '✗ None available at the source';
    return { text, tone };
  }
  const baseText = `${formatQuantity(line.availableBaseQty, base?.decimalPlaces ?? 3)} ${base?.unitCode ?? ''}`.trim();
  let text = `Available at source: ${baseText}`;
  if (unit && base && unit.conversionFactorToBase !== 1 && unit.conversionFactorToBase > 0) {
    const scale = 10 ** Math.max(0, unit.decimalPlaces);
    const inUnit = Math.floor((line.availableBaseQty / unit.conversionFactorToBase) * scale + 1e-9) / scale;
    text += ` = ${formatQuantity(inUnit, unit.decimalPlaces)} ${unit.unitCode}`;
  }
  if (line.status === 'Partial') text += ' — less than requested';
  return { text, tone };
}

// ---- Server problem -> row errors ----

/**
 * Maps a ProblemDetails onto dialog rows: `lines[i].*` field errors -> row i (request order = row order); anything else
 * (`status`, `IdempotencyKey`, `reason`, unmatched) becomes the form banner.
 */
export function mapRowProblem(problem: ApiProblem | null | undefined): RowErrors {
  const out: RowErrors = { rows: {}, form: null };
  const entries = Object.entries(problem?.errors ?? {});
  if (entries.length === 0) {
    out.form = problemMessage(problem);
    return out;
  }
  const banner: string[] = [];
  for (const [field, messages] of entries) {
    const m = /lines\[(\d+)\]/i.exec(field);
    const text = messages.join(' ');
    if (m) {
      const i = Number(m[1]);
      out.rows[i] = out.rows[i] ? `${out.rows[i]} ${text}` : text;
    } else banner.push(text);
  }
  if (banner.length > 0) out.form = banner.join(' ');
  return out;
}
