import type { FormControl, FormGroup, NonNullableFormBuilder } from '@angular/forms';
import { Validators } from '@angular/forms';
import { roundMoney } from '../../shared/money/money';
import type { AllocationBasis, CostAdjustmentRequest, PurchaseCharge, PurchaseChargeRequest, PurchaseChargeType } from './purchase-charges.models';

// R3c: pure helpers of the typed-charges editor (purchase form and the late landed-cost dialog).

export type ChargeGroup = FormGroup<{
  chargeTypeId: FormControl<string>;
  amount: FormControl<number | null>;
  allocationBasis: FormControl<AllocationBasis>;
  supplierBillRef: FormControl<string>;
}>;

export const SUPPLIER_BILL_REF_MAX = 60;
export const MAX_CHARGES = 50;

export const BASIS_OPTIONS: readonly { value: AllocationBasis; label: string }[] = [
  { value: 'Value', label: 'By value' },
  { value: 'Quantity', label: 'By quantity' },
];

export const basisLabel = (b: AllocationBasis): string => BASIS_OPTIONS.find((o) => o.value === b)?.label ?? b;

/** One charge row. A charge amount must be above zero; the type is required. */
export function newChargeGroup(fb: NonNullableFormBuilder, chargeTypeId = ''): ChargeGroup {
  return fb.group({
    chargeTypeId: [chargeTypeId, Validators.required],
    amount: [null as number | null, [Validators.required, Validators.min(0.0001)]],
    allocationBasis: ['Value' as AllocationBasis],
    supplierBillRef: ['', Validators.maxLength(SUPPLIER_BILL_REF_MAX)],
  });
}

export interface ChargeValue {
  chargeTypeId?: string | null;
  amount?: number | string | null;
  allocationBasis?: AllocationBasis | null;
  supplierBillRef?: string | null;
}

const amountOf = (v: ChargeValue): number | null => {
  if (v.amount === null || v.amount === undefined || v.amount === '') return null;
  const n = Number(v.amount);
  return Number.isFinite(n) ? n : null;
};

/** A row with a type and an amount above zero (the others are ignored by previews). */
export const isCompleteCharge = (v: ChargeValue): boolean => !!v.chargeTypeId && (amountOf(v) ?? 0) > 0;

/** The request charges of the complete rows. */
export function chargeRequests(values: readonly ChargeValue[]): PurchaseChargeRequest[] {
  return values.filter(isCompleteCharge).map((v) => {
    const ref = (v.supplierBillRef ?? '').trim();
    return { chargeTypeId: v.chargeTypeId!, amount: amountOf(v)!, allocationBasis: v.allocationBasis ?? 'Value', ...(ref ? { supplierBillRef: ref } : {}) };
  });
}

/** Sum of the complete rows, rounded to the document currency's precision. */
export function chargesTotal(values: readonly ChargeValue[], places = 2): number {
  return roundMoney(values.filter(isCompleteCharge).reduce((sum, v) => sum + amountOf(v)!, 0), places);
}

/** Active types, plus the inactive one a row still points at. */
export function selectableChargeTypes(types: readonly PurchaseChargeType[], currentId?: string | null): PurchaseChargeType[] {
  return types.filter((t) => t.isActive || t.id === currentId);
}

/** The type a new row starts with: the first active one (sorted by `sortOrder`), '' when there is none. */
export function defaultChargeTypeId(types: readonly PurchaseChargeType[]): string {
  return [...types].filter((t) => t.isActive).sort((a, b) => a.sortOrder - b.sortOrder)[0]?.id ?? '';
}

/** Per-line allocation of one stored charge, by line id (0 when the charge has none for that line). */
export function allocationFor(charge: PurchaseCharge, lineId: string): number {
  return charge.allocations.find((a) => a.purchaseOrderLineId === lineId)?.amount ?? 0;
}

/** Typed charges of the original bill (no late landed-cost document). */
export const billCharges = (charges: readonly PurchaseCharge[] | null | undefined): PurchaseCharge[] => (charges ?? []).filter((c) => !c.costAdjustmentId);
/** Late landed-cost charges (and the negative ones of reversals). */
export const lateCharges = (charges: readonly PurchaseCharge[] | null | undefined): PurchaseCharge[] => (charges ?? []).filter((c) => !!c.costAdjustmentId);

/** E12: free goods (every line weighs 0 by value) share a by-value charge equally: flag it. */
export function hasEqualSplitCharge(charges: readonly ChargeValue[], lineGrossValues: readonly number[]): boolean {
  return lineGrossValues.length > 1 && lineGrossValues.every((g) => g === 0) && charges.some((c) => isCompleteCharge(c) && (c.allocationBasis ?? 'Value') === 'Value');
}

/** Unit cost per base unit: 2 to 6 decimals (per-base-unit costs keep 6). */
export function formatUnitCost(n: number | null | undefined, symbol = '₹'): string {
  if (n == null || !Number.isFinite(n)) return '—';
  return symbol + n.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 6 });
}

/** Document amount: 2 decimals, minus sign for negatives (reversal documents carry negative charges). */
export function formatAmount(n: number | null | undefined, symbol = '₹'): string {
  if (n == null || !Number.isFinite(n)) return '—';
  return (n < 0 ? '−' : '') + symbol + Math.abs(n).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
}

/** The request of a landed-cost preview/confirm: the complete charges, the date and the trimmed reason. */
export function costAdjustmentRequest(v: { adjustmentDate: string; reason: string; charges: readonly ChargeValue[] }): CostAdjustmentRequest {
  return { adjustmentDate: v.adjustmentDate || null, reason: v.reason.trim() || null, charges: chargeRequests(v.charges) };
}

/** Client mirror of the late-charge rules: a reason, a date within [purchase date, today], at least one complete charge. */
export function validateCostAdjustment(v: { adjustmentDate: string; reason: string; charges: readonly ChargeValue[] }, purchaseDate: string, today: string): Record<string, string> {
  const errors: Record<string, string> = {};
  if (!v.reason.trim()) errors['reason'] = 'A reason is required.';
  if (!v.adjustmentDate) errors['adjustmentDate'] = 'Choose the date.';
  else if (v.adjustmentDate < purchaseDate) errors['adjustmentDate'] = 'The date cannot be before the purchase date.';
  else if (v.adjustmentDate > today) errors['adjustmentDate'] = 'The date cannot be in the future.';
  if (chargeRequests(v.charges).length === 0) errors['charges'] = 'Add at least one charge above zero.';
  return errors;
}

/** True when `charges` of a purchase include a late landed-cost document (the cancel is then refused until it is reversed). */
export const hasLateCharges = (charges: readonly PurchaseCharge[] | null | undefined): boolean => lateCharges(charges).length > 0;
