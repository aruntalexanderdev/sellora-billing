import { TestBed } from '@angular/core/testing';
import { A4Invoice } from './a4-invoice';
import type { PrintDocumentDto, PrintLine } from './print.models';

const line = (o: Partial<PrintLine> = {}): PrintLine => ({ sn: 1, name: 'Pen', hsn: '9608', enteredQty: 2, unitCode: 'BOX', rate: 120, discount: 0, taxableValue: 0, taxRate: 0, taxAmount: 0, lineTotal: 240, ...o });

const doc = (o: Partial<PrintDocumentDto> = {}): PrintDocumentDto => ({
  documentType: 'consignment', format: 'A4', title: 'Delivery Challan – Stock Transfer', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: [], gstin: null, phone: null, registrationType: 'Regular', logoId: null },
  party: { label: 'Consignee', name: 'Kochi Store', addressLines: [] },
  meta: { number: 'CON-1', date: '2026-12-04', branchName: 'Main', references: [], createdBy: 'a', details: [{ label: 'Vehicle', value: 'KL-07-AB-1234' }] },
  lines: [line(), line({ sn: 2, name: 'Ink', enteredQty: 5, unitCode: 'PCS', rate: 10, lineTotal: 50 })],
  taxSummary: [], totals: { taxable: 0, tax: 0, billDiscount: 0, charges: 0, net: 290, paid: 0, due: 0 },
  currency: { code: 'INR', symbol: '₹', rate: 1, decimals: 2, baseCode: 'INR' }, amountInWords: 'Two Hundred Ninety Rupees Only',
  columns: { hsn: true, mrp: false, discount: false, youSaved: false, value: true }, layout: 'Challan', ...o,
});

function render(d: PrintDocumentDto) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ imports: [A4Invoice] });
  const f = TestBed.createComponent(A4Invoice);
  f.componentRef.setInput('doc', d);
  f.detectChanges();
  return f.nativeElement as HTMLElement;
}
const heads = (el: HTMLElement) => Array.from(el.querySelectorAll('.inv-lines thead th')).map((t) => t.textContent?.trim());

describe('A4 challan layout (P3)', () => {
  it('renders #, Item, HSN, Qty exactly as saved, Rate and Value, details rows, no tax block and no qty total', () => {
    const el = render(doc());
    expect(heads(el)).toEqual(['#', 'Item', 'HSN', 'Qty', 'Rate', 'Value']);
    const text = el.textContent ?? '';
    expect(text).toContain('2 BOX');
    expect(text).toContain('5 PCS');
    expect(text).toContain('Vehicle: KL-07-AB-1234');
    expect(text).toContain('Total value');
    expect(text).toContain('₹290.00');
    expect(el.querySelector('.tax-summary')).toBeNull();
    expect(text).not.toContain('Taxable');
    expect(text).not.toMatch(/Total (qty|quantity)/i);
    expect(text).not.toContain('Amount in words');
  });

  it('hides Rate, Value and the value total when columns.value is false', () => {
    const el = render(doc({ columns: { hsn: true, mrp: false, discount: false, youSaved: false, value: false } }));
    expect(heads(el)).toEqual(['#', 'Item', 'HSN', 'Qty']);
    expect(el.textContent).not.toContain('Total value');
    expect(el.textContent).not.toContain('₹');
  });

  it('hides HSN when columns.hsn is false', () => {
    expect(heads(render(doc({ columns: { hsn: false, mrp: false, discount: false, youSaved: false, value: true } })))).toEqual(['#', 'Item', 'Qty', 'Rate', 'Value']);
  });

  it('renders a group header row whenever the group changes, keeping the given order', () => {
    const el = render(doc({ lines: [line({ group: 'CN-1 → Kochi' }), line({ sn: 2, group: 'CN-1 → Kochi' }), line({ sn: 3, name: 'Ink', group: 'CN-2 → Tvm' })] }));
    const groups = Array.from(el.querySelectorAll('.group-row')).map((r) => r.textContent?.trim());
    expect(groups).toEqual(['CN-1 → Kochi', 'CN-2 → Tvm']);
    const rows = Array.from(el.querySelectorAll('.inv-lines tbody tr')).map((r) => r.classList.contains('group-row') ? 'G' : 'L');
    expect(rows).toEqual(['G', 'L', 'L', 'G', 'L']);
  });

  it('shows the CANCELLED watermark, copy labels and signature as for invoices', () => {
    const el = render(doc({ isCancelled: true, copyLabels: ['ORIGINAL FOR CONSIGNEE'], signatureLabel: 'Authorised Signatory' }));
    expect(el.textContent).toContain('CANCELLED');
    expect(el.textContent).toContain('ORIGINAL FOR CONSIGNEE');
    expect(el.textContent).toContain('Authorised Signatory');
  });
});

describe('A4 voucher layout (P3)', () => {
  it('renders Particulars | Amount, amount in words and no tax block', () => {
    const el = render(doc({
      layout: 'Voucher', title: 'Expense Voucher', party: null,
      lines: [line({ name: 'Rent – November', lineTotal: 1000 })], totals: { taxable: 0, tax: 0, billDiscount: 0, charges: 0, net: 1000, paid: 0, due: 0 },
      amountInWords: 'One Thousand Rupees Only',
    }));
    expect(heads(el)).toEqual(['Particulars', 'Amount']);
    const text = el.textContent ?? '';
    expect(text).toContain('Rent – November');
    expect(text).toContain('₹1,000.00');
    expect(text).toContain('Amount in words: One Thousand Rupees Only');
    expect(el.querySelector('.tax-summary')).toBeNull();
    expect(text).not.toContain('Qty');
  });
});

describe('A4 invoice layout stays unchanged (P3)', () => {
  it('defaults to the invoice layout when layout and details are absent', () => {
    const d = doc({ layout: undefined, title: 'Tax Invoice', meta: { number: 'INV-1', date: '2026-12-04', branchName: 'Main', references: [], createdBy: 'a' }, columns: { hsn: true, mrp: false, discount: false, youSaved: false } });
    const el = render(d);
    expect(heads(el)).toEqual(['#', 'Item', 'HSN', 'Qty', 'Rate', 'Taxable', 'Tax %', 'Amount']);
    expect(el.querySelector('.tax-summary')).not.toBeNull();
    expect(el.textContent).toContain('Amount in words');
    expect(el.querySelector('.detail')).toBeNull();
  });

  it('shows details rows on invoices too', () => {
    expect(render(doc({ layout: 'Invoice' })).textContent).toContain('Vehicle: KL-07-AB-1234');
  });
});
