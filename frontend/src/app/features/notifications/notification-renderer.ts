import type { NotificationDto } from './notifications.models';

/**
 * Single place that turns `Type` + structured `Payload` into text (NT-D15). Payload keys are read defensively because the
 * payload contract is open-ended per type; anything missing degrades to a shorter sentence, never an exception.
 * Assumed keys: name/productName, field, old, new, effectiveFrom, amount, quantity, reason, count, items[{name, field, old, new}].
 */
export interface RenderedNotification {
  text: string;
  /** Extra lines (bulk items, reasons), shown when the item is expanded. */
  details: string[];
}

type Payload = Record<string, unknown>;
type Template = (n: NotificationDto, p: Payload) => string;

const moneyFormats = new Map<string, Intl.NumberFormat>();

function str(p: Payload, ...keys: string[]): string | null {
  for (const k of keys) {
    const v = p[k];
    if (typeof v === 'string' && v.trim() !== '') return v;
    if (typeof v === 'number') return String(v);
  }
  return null;
}

function num(p: Payload, ...keys: string[]): number | null {
  for (const k of keys) {
    const v = p[k];
    if (typeof v === 'number' && Number.isFinite(v)) return v;
  }
  return null;
}

/** Money in the payload's currency (`currencyCode`), INR when absent or unknown. */
export function formatMoney(v: number, currency?: string | null): string {
  const code = currency && /^[A-Z]{3}$/.test(currency) ? currency : 'INR';
  let fmt = moneyFormats.get(code);
  if (!fmt) {
    try {
      fmt = new Intl.NumberFormat('en-IN', { style: 'currency', currency: code, maximumFractionDigits: 2 });
    } catch {
      fmt = new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', maximumFractionDigits: 2 });
    }
    moneyFormats.set(code, fmt);
  }
  return fmt.format(v);
}

/** 'sellingPrice' / 'selling_price' -> 'Selling price'. */
export function humanizeField(field: string): string {
  const words = field.replace(/[_-]+/g, ' ').replace(/([a-z0-9])([A-Z])/g, '$1 $2').trim().toLowerCase();
  return words ? words[0].toUpperCase() + words.slice(1) : field;
}

/** "1 Jan" style effective date (year added only when it is not the current one). */
export function formatEffective(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const sameYear = d.getFullYear() === new Date().getFullYear();
  return d.toLocaleDateString('en-IN', sameYear ? { day: 'numeric', month: 'short' } : { day: 'numeric', month: 'short', year: 'numeric' });
}

function value(field: string | null, v: unknown): string {
  if (v === null || v === undefined || v === '') return '-';
  if (typeof v === 'number') return field && /price|amount|cost|rate/i.test(field) ? formatMoney(v) : String(v);
  return String(v);
}

function change(field: string | null, o: unknown, nw: unknown): string {
  return `${value(field, o)} → ${value(field, nw)}`;
}

function by(n: NotificationDto): string {
  if (!n.actorName) return '';
  return n.actorBranchName ? ` by ${n.actorName} (${n.actorBranchName})` : ` by ${n.actorName}`;
}

const doc = (n: NotificationDto, fallback: string) => n.documentNo ?? fallback;
const withBy = (verb: string, label: string): Template => (n) => `${label} ${doc(n, '')}`.trim() + ` ${verb}${by(n)}`;
const transfer = (verb: string): Template => (n) => `Transfer ${doc(n, '')}`.trim() + ` ${verb}${by(n)}`;
const purchase = (verb: string): Template => (n, p) => {
  const amt = num(p, 'amount', 'paidAmount', 'total');
  return `Purchase ${doc(n, '')}`.trim() + ` ${verb}${amt !== null ? ` (${formatMoney(amt, str(p, 'currencyCode'))})` : ''}${by(n)}`;
};
const entity = (label: string, verb: string): Template => (n, p) => {
  const name = str(p, 'name', 'code', 'productName') ?? n.documentNo;
  return `${label}${name ? ` ${name}` : ''} ${verb}${by(n)}`;
};

const TEMPLATES: Record<string, Template> = {
  'transfer.requester-approval-needed': (n) => `Transfer ${doc(n, '')} needs your approval (requested${by(n)})`.replace('  ', ' '),
  'transfer.requested': (n) => `Transfer ${doc(n, '')} requested${by(n)}`.replace('  ', ' '),
  'transfer.requester-approved': transfer('approved by requester, sent to source'),
  'transfer.approved': transfer('approved'),
  'transfer.rejected': transfer('rejected'),
  'transfer.cancelled': transfer('cancelled'),
  'transfer.dispatch-needed': transfer('approved, ready to dispatch'),
  'transfer.closed': transfer('closed'),
  'transfer.partially-received': transfer('partially received'),
  'transfer.received': transfer('received in full'),
  'transfer.shortage': transfer('has a shortage to resolve'),
  'transfer.shortage-written-off': transfer('shortage written off'),

  'shipment.planned': withBy('planned', 'Shipment'),
  'shipment.vehicle-assigned': withBy('vehicle assigned', 'Shipment'),
  'consignment.loaded': withBy('loaded', 'Consignment'),
  'shipment.dispatched': withBy('dispatched, in transit', 'Shipment'),
  'consignment.arrived': withBy('arrived, awaiting receipt', 'Consignment'),
  'receipt.recorded': withBy('receipt recorded, awaiting approval', 'Transfer'),
  'receipt.approved': withBy('receipt approved', 'Transfer'),
  'receipt.rejected': withBy('receipt rejected', 'Transfer'),
  'sendback.created': withBy('send-back created', 'Transfer'),
  'sendback.receive-needed': withBy('send-back awaiting receipt', 'Transfer'),
  'sendback.received': withBy('send-back received', 'Transfer'),
  'sendback.cancelled': withBy('send-back cancelled', 'Transfer'),

  'offer.approval-needed': entity('Offer', 'needs your approval, sent'),
  'offer.approved': entity('Offer', 'approved'),
  'offer.rejected': (n, p) => `${entity('Offer', 'rejected')(n, p)}${str(p, 'reason') ? `: ${str(p, 'reason')}` : ''}`,

  'purchase.created': purchase('created'),
  'purchase.edited': purchase('edited'),
  'purchase.cancelled': purchase('cancelled'),
  'purchase.payment-partial': purchase('partially paid'),
  'purchase.payment-paid': purchase('fully paid'),
  'purchase.payment-reversed': purchase('payment reversed'),
  'purchase.refund': purchase('refund recorded'),
  'purchase.return': purchase('return created'),

  'tax.component.created': entity('Tax component', 'created'),
  'tax.component.updated': entity('Tax component', 'updated'),
  'tax.component.status-changed': (n, p) => entity('Tax component', p['isActive'] === false ? 'deactivated' : 'activated')(n, p),
  'tax.profile.created': entity('Tax profile', 'created'),
  'tax.profile.updated': entity('Tax profile', 'updated'),
  'tax.profile.status-changed': (n, p) => entity('Tax profile', p['isActive'] === false ? 'deactivated' : 'activated')(n, p),
  'tax.profile.version-added': (n, p) => {
    const eff = str(p, 'effectiveFrom', 'effectiveDate');
    const name = str(p, 'name', 'profileName', 'code') ?? n.documentNo;
    return `New version of tax profile${name ? ` ${name}` : ''}${eff ? `, effective ${formatEffective(eff)}` : ''}${by(n)}`;
  },
  'tax.assignment.changed': (n, p) => `Tax assignment changed${str(p, 'name', 'productName') ? ` for ${str(p, 'name', 'productName')}` : ''}${by(n)}`,
  'tax.assignment.overrides-cleared': (n, p) => `Redundant tax overrides cleared${num(p, 'count') !== null ? ` (${num(p, 'count')})` : ''}${by(n)}`,

  'price.changed': (n, p) => {
    const name = str(p, 'productName', 'name') ?? n.documentNo ?? 'product';
    const unit = str(p, 'unitLabel', 'unit');
    const field = str(p, 'field');
    const label = !field || field === 'price' ? 'Selling price' : humanizeField(field);
    const o = p['old'] ?? p['oldPrice'];
    const nw = p['new'] ?? p['newPrice'];
    return `${label} ${name}${unit ? ` (${unit})` : ''} ${change('price', o, nw)}${by(n)}`;
  },
  'price.bulk-changed': (n, p) => {
    const count = num(p, 'count') ?? (Array.isArray(p['items']) ? (p['items'] as unknown[]).length : null);
    return `Prices updated${count !== null ? ` for ${count} products` : ''}${by(n)}`;
  },

  'product.created': entity('Product', 'created'),
  'product.updated': entity('Product', 'updated'),
  'product.status-changed': (n, p) => entity('Product', p['isActive'] === false ? 'deactivated' : 'activated')(n, p),
  'category.created': entity('Category', 'created'),
  'category.updated': entity('Category', 'updated'),
  'category.status-changed': (n, p) => entity('Category', p['isActive'] === false ? 'deactivated' : 'activated')(n, p),
  'user.password-reset-requested': (_n, p) => `${str(p, 'displayName', 'username') ?? 'A user'} asked for a password reset`,
  // Title is the headline; the (possibly multi-line) message goes to the expandable details (see renderNotification).
  announcement: (n, p) => str(p, 'title') ?? str(p, 'message') ?? `Announcement${by(n)}`,
};

function detailLines(p: Payload): string[] {
  const lines: string[] = [];
  const reason = str(p, 'reason', 'note');
  if (reason) lines.push(`Reason: ${reason}`);
  // Old -> new for edits (products, tax profiles/components): changes[{field, old, new}] (BR14).
  const changes = p['changes'];
  if (Array.isArray(changes)) {
    for (const c of changes as Payload[]) {
      if (!c || typeof c !== 'object') continue;
      const field = str(c, 'field');
      lines.push(`${field ? humanizeField(field) : 'Change'}: ${change(field, c['old'], c['new'])}`);
    }
  }
  const items = p['items'];
  if (Array.isArray(items)) {
    for (const it of items as Payload[]) {
      if (!it || typeof it !== 'object') continue;
      const name = str(it, 'name', 'productName') ?? '';
      const field = str(it, 'field');
      const hasChange = 'old' in it || 'new' in it;
      lines.push(`${name}${hasChange ? ` ${change(field ?? 'price', it['old'], it['new'])}` : ''}`.trim());
    }
  }
  return lines.filter((l) => l !== '');
}

/** Announcement body as lines; empty when the message is already the headline (no title). */
function announcementLines(p: Payload): string[] {
  const message = typeof p['message'] === 'string' ? (p['message'] as string) : '';
  if (!str(p, 'title') || message.trim() === '') return [];
  return message.split(/\r?\n/).map((l) => l.trim()).filter((l) => l !== '');
}

export function renderNotification(n: NotificationDto): RenderedNotification {
  const p: Payload = n.payload && typeof n.payload === 'object' ? n.payload : {};
  const template = TEMPLATES[n.type];
  let text: string;
  try {
    text = template ? template(n, p).replace(/\s+/g, ' ').trim() : '';
  } catch {
    text = '';
  }
  if (!text) text = `${n.documentNo ? `${n.documentNo}: ` : ''}Update received${by(n)}`;
  let details: string[] = [];
  try {
    details = n.type === 'announcement' ? announcementLines(p) : detailLines(p);
  } catch {
    details = [];
  }
  return { text, details };
}

/** "5 min ago" style relative time. */
export function relativeTime(iso: string, now: number = Date.now()): string {
  const t = new Date(iso).getTime();
  if (Number.isNaN(t)) return '';
  const s = Math.max(0, Math.round((now - t) / 1000));
  if (s < 45) return 'just now';
  const m = Math.round(s / 60);
  if (m < 60) return `${m} min ago`;
  const h = Math.round(m / 60);
  if (h < 24) return `${h} h ago`;
  const d = Math.round(h / 24);
  if (d < 7) return `${d} d ago`;
  return new Date(iso).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
}

export const ACTION_TYPE_LABELS: Record<string, (count: number) => string> = {
  'transfer.approve-request': (c) => `${c} ${c === 1 ? 'transfer' : 'transfers'} waiting for your request approval`,
  'transfer.approve': (c) => `${c} ${c === 1 ? 'transfer' : 'transfers'} waiting for your approval`,
  'transfer.dispatch': (c) => `${c} ${c === 1 ? 'transfer' : 'transfers'} ready to dispatch`,
  'consignment.receive': (c) => `${c} ${c === 1 ? 'consignment' : 'consignments'} waiting to be received`,
  'receipt.approve': (c) => `${c} ${c === 1 ? 'receipt' : 'receipts'} to approve`,
  'shortage.resolve': (c) => `${c} ${c === 1 ? 'shortage' : 'shortages'} to resolve`,
  'sendback.receive': (c) => `${c} ${c === 1 ? 'send-back' : 'send-backs'} waiting to be received`,
  'offer.approve': (c) => `${c} ${c === 1 ? 'offer' : 'offers'} waiting for your approval`,
  'user.reset-password': (c) => `${c} password ${c === 1 ? 'reset request' : 'reset requests'} waiting`,
};

export function actionTypeLabel(actionType: string, count: number): string {
  return ACTION_TYPE_LABELS[actionType]?.(count) ?? `${count} pending ${count === 1 ? 'action' : 'actions'}`;
}
