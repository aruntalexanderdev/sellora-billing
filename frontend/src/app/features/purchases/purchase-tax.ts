import type { FormGroup } from '@angular/forms';
import { applyProblem } from '../../core/http/api-errors';
import type { ApiProblem } from '../../core/auth/auth.models';
import { roundMoney } from '../../shared/money/money';
import { billDiscountFields, type BillDiscountMode } from '../../shared/tax/bill-discount';
import { hsnLineIndex, hsnLineMessage } from '../../shared/tax/hsn';
import { displayRows } from '../../shared/tax/tax-breakdown';
import type { PreviewPlan } from '../../shared/tax/tax-preview.service';
import type { TaxRowView } from '../../shared/tax/tax-preview.models';
import { proratedCredit } from '../../shared/units/return-units';
import type { PurchaseChargeRequest } from './purchase-charges.models';

export { billDiscountFields, type BillDiscountMode };

export interface PurchasePreviewInput {
  supplierId: string;
  purchaseDate: string;
  ratesIncludeTax: boolean;
  billDiscountMode: BillDiscountMode;
  billDiscountPercent: number | null;
  billDiscountAmount: number | null;
  /** Legacy single bill-charges amount; the form now sends typed `charges` instead. */
  billCharges?: number | null;
  /** R3c: complete typed charges (see `chargeRequests`); when present they replace `billCharges` in the request. */
  charges?: PurchaseChargeRequest[];
  lines: {
    productId: string;
    productUnitId: string;
    qty: number | null;
    rate: number | null;
    otherCharges: number | null;
    discount: number | null;
  }[];
}

/**
 * The `/api/v1/tax/preview` request for a purchase form. Only complete rows (product, unit, qty > 0, rate) are
 * sent; `rows` maps the response `index` back to the form row. `null` while there is no supplier, date or complete row.
 */
export function buildPurchasePreview(input: PurchasePreviewInput): PreviewPlan | null {
  if (!input.supplierId || !input.purchaseDate) return null;
  const rows: number[] = [];
  const lines = input.lines.flatMap((l, i) => {
    if (!l.productId || !l.productUnitId || !l.qty || l.qty <= 0 || l.rate == null) return [];
    rows.push(i);
    return [{ productId: l.productId, productUnitId: l.productUnitId, qty: l.qty, unitPrice: l.rate, discount: l.discount ?? 0, otherCharges: l.otherCharges ?? 0 }];
  });
  if (lines.length === 0) return null;
  const bill = billDiscountFields(input.billDiscountMode, input.billDiscountPercent, input.billDiscountAmount);
  return {
    rows,
    request: {
      direction: 'Purchase',
      partyId: input.supplierId,
      date: input.purchaseDate,
      ratesIncludeTax: input.ratesIncludeTax,
      ...bill,
      // R3c: typed charges replace the single amount (the server needs billCharges to be 0 or their sum, so it is left out).
      ...(input.charges && input.charges.length > 0 ? { charges: input.charges } : { billCharges: input.billCharges ?? 0 }),
      lines,
    },
  };
}

/**
 * Maps a save/preview ProblemDetails onto the purchase form: `lines[i].rate|qty|productUnitId|productId|supplierBatchNumber`
 * land on the line control, `billDiscount` on the active bill discount control, `charges[i].amount|chargeTypeId` on the charge row, `supplierId` on its control.
 * `branchId`, `lines` (rate changed during save) and anything unknown come back as the banner message.
 */
export function applyPurchaseProblem(form: FormGroup, problem: ApiProblem | null | undefined, mode: BillDiscountMode): string | null {
  const errors = Object.entries(problem?.errors ?? {});
  if (errors.length === 0) return applyProblem(form, problem);
  const control: Record<string, string> = {
    billdiscount: mode === 'percent' ? 'billDiscountPercent' : 'billDiscountAmount',
  };
  const banner: string[] = [];
  const forControls: Record<string, string[]> = {};
  for (const [field, messages] of errors) {
    const key = field.toLowerCase();
    if (hsnLineIndex(field) != null) {
      // T11: a GST taxable product without HSN. Names the item and marks its product control.
      banner.push(hsnLineMessage(field, messages.join(' ')));
      const control = form.get(['lines', String(hsnLineIndex(field)), 'productId']);
      control?.setErrors({ ...(control.errors ?? {}), server: messages.join(' ') });
      control?.markAsTouched();
    } else if (key === 'branchid' || key === 'lines') banner.push(messages.join(' '));
    else if (control[key]) forControls[control[key]] = messages;
    else forControls[field] = messages;
  }
  if (Object.keys(forControls).length > 0) {
    const rest = applyProblem(form, { ...problem, errors: forControls });
    if (rest) banner.push(rest);
  }
  if (banner.length === 0) return null;
  const text = banner.join(' ');
  return problem?.traceId && !text.includes(problem.traceId) ? `${text} (Ref: ${problem.traceId})` : text;
}

/** Warning text for a `lines[i].hsnCode` / `supplierId` field, prefixed with the item number (`rows` maps a request index to its form row). */
export const warningLabel = hsnLineMessage;

export interface ReturnTaxEstimate {
  taxable: number;
  tax: number;
  rows: TaxRowView[];
}

/**
 * Estimated tax of returning `returnBaseQty` of a purchase line: the original line's rows prorated by base quantity
 * (legacy rows as one "Tax" row). The server reverses the rows exactly on save and is authoritative.
 */
export function estimateReturnTax(
  line: { baseQty: number; taxableValue: number; taxAmount: number; taxes?: readonly TaxRowView[] | null },
  returnBaseQty: number,
  places = 2,
): ReturnTaxEstimate {
  const share = (n: number) => roundMoney(proratedCredit(n, returnBaseQty, line.baseQty), places);
  const source: readonly TaxRowView[] = line.taxes && line.taxes.length > 0 ? line.taxes : [];
  const rows = displayRows(source).map((r) => ({
    ...r,
    baseAmount: r.method === 'AmountPerBaseUnit' ? roundMoney(proratedCredit(r.baseAmount, returnBaseQty, line.baseQty), 3) : share(r.baseAmount),
    taxAmount: share(r.taxAmount),
  }));
  return { taxable: share(line.taxableValue), tax: source.length > 0 ? rows.reduce((s, r) => s + r.taxAmount, 0) : share(line.taxAmount), rows };
}
