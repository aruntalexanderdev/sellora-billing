import { TestBed } from '@angular/core/testing';
import { A4Invoice } from './a4-invoice';
import { exchangeRateLine, referenceLine, showPaidDue } from './print.format';
import type { PrintCurrency, PrintDocumentDto } from './print.models';
import { ThermalReceipt } from './thermal-receipt';

/**
 * Browser/PDF parity (print-documents P2, AC29, BR2/BR11): the expected strings below are the SAME literals asserted for the backend PDF data
 * (backend/tests/Sellora.Tests/Printing/PrintP2Tests.cs PdfData_FormatsMoneyReferencesAndExchangeRateLikeTheBrowser). If one side changes, both specs must.
 */
const usd: PrintCurrency = { code: 'USD', symbol: '$', rate: 83.1, decimals: 2, baseCode: 'INR' };

const doc = (o: Partial<PrintDocumentDto> = {}): PrintDocumentDto => ({
  documentType: 'purchase', format: 'A4', title: 'Goods Received Note', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: [], gstin: null, phone: null, registrationType: 'Regular', logoId: null },
  party: { label: 'Supplier', name: 'Global Ingredients Inc.', addressLines: [] },
  meta: { number: 'GRN-1', date: '2026-09-05', branchName: 'Main', createdBy: 'a', references: [{ type: 'Supplier invoice', number: 'SI-77', date: null }] },
  lines: [{ sn: 1, name: 'Ponni Rice', hsn: '1006', enteredQty: 10, unitCode: 'BAG', rate: 100, discount: 0, taxableValue: 1000, taxRate: 5, taxAmount: 50, lineTotal: 1050 }],
  taxSummary: [{ componentCode: 'GST', rate: 5, taxable: 1000, tax: 50 }],
  totals: { taxable: 1000, tax: 50, billDiscount: 0, charges: 0, net: 1050, paid: 0, due: 0 },
  currency: usd, amountInWords: 'One Thousand Fifty Dollars Only',
  columns: { hsn: true, mrp: false, discount: false, youSaved: false }, ...o,
});

function a4(d: PrintDocumentDto): string {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ imports: [A4Invoice] });
  const f = TestBed.createComponent(A4Invoice);
  f.componentRef.setInput('doc', d);
  f.detectChanges();
  return (f.nativeElement as HTMLElement).textContent ?? '';
}
function thermal(d: PrintDocumentDto): string {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ imports: [ThermalReceipt] });
  const f = TestBed.createComponent(ThermalReceipt);
  f.componentRef.setInput('doc', d);
  f.componentRef.setInput('widthMm', 80);
  f.detectChanges();
  return (f.nativeElement as HTMLElement).textContent ?? '';
}

describe('browser template and PDF data parity', () => {
  it('exchange-rate line is "Exchange rate: 1 USD = 83.10 INR" in util, A4 and thermal', () => {
    const expected = 'Exchange rate: 1 USD = 83.10 INR';
    expect(exchangeRateLine(usd)).toBe(expected);
    expect(a4(doc())).toContain(expected);
    expect(thermal(doc({ format: 'T80' }))).toContain(expected);
  });

  it.each([
    [83.1, 'Exchange rate: 1 USD = 83.10 INR'],
    [0.012, 'Exchange rate: 1 USD = 0.012 INR'],
    [83.123456, 'Exchange rate: 1 USD = 83.123456 INR'],
    [1234.5, 'Exchange rate: 1 USD = 1234.50 INR'], // no digit grouping, like the PDF "0.00####"
  ])('rate %s uses the backend rate format', (rate, expected) => {
    expect(exchangeRateLine({ ...usd, rate })).toBe(expected);
  });

  it('prints the line offer under its item and the bill offer as its own row, on A4 and thermal (R5a, AC22)', () => {
    const base = doc();
    const withOffers = { lines: [{ ...base.lines[0], discount: 60, offer: { name: 'Snack Week', amount: 60 } }], totals: { ...base.totals, billOffer: { name: 'New Year Saver', amount: 100 } } };
    for (const text of [a4(doc(withOffers)), thermal(doc({ ...withOffers, format: 'T80' }))]) {
      expect(text).toContain('Snack Week: -$60.00');
      expect(text).toMatch(/New Year Saver\s*-\$100\.00/);
    }
    expect(a4(base)).not.toContain('Snack Week');
  });

  it('no exchange-rate line when the document currency is the base currency', () => {
    const inr: PrintCurrency = { code: 'INR', symbol: '₹', rate: 1, decimals: 2, baseCode: 'INR' };
    expect(exchangeRateLine(inr)).toBeNull();
    expect(a4(doc({ currency: inr }))).not.toContain('Exchange rate');
    expect(thermal(doc({ currency: inr, format: 'T80' }))).not.toContain('Exchange rate');
  });

  it('reference line is "<type>: <no> (dd-MM-yyyy)" with the date part omitted when null', () => {
    expect(referenceLine({ type: 'Original invoice', number: 'INV-1', date: '2026-12-01' })).toBe('Original invoice: INV-1 (01-12-2026)');
    expect(referenceLine({ type: 'Supplier invoice', number: 'SI-77', date: null })).toBe('Supplier invoice: SI-77');
  });

  it.each([
    [0, 0, false],
    [0, 50, true],
    [50, 0, true],
    [100, 183.2, true],
  ])('Paid/Due with paid=%s due=%s: shown=%s in util, A4 and thermal (backend ShowPaidDue)', (paid, due, shown) => {
    const d = doc({ totals: { taxable: 1000, tax: 50, billDiscount: 0, charges: 0, net: 1050, paid, due } });
    expect(showPaidDue({ paid, due })).toBe(shown);
    for (const text of [a4(d), thermal({ ...d, format: 'T80' })]) {
      expect(text.includes("Paid") && text.includes("Due")).toBe(shown);
    }
  });

  it('document date is dd-MM-yyyy in A4 and thermal, like the PDF', () => {
    const d = doc({ meta: { ...doc().meta, date: '2026-12-04' } });
    expect(a4(d)).toContain('04-12-2026');
    expect(thermal({ ...d, format: 'T80' })).toContain('04-12-2026');
    expect(a4(d)).not.toContain('2026-12-04');
  });

  it('a Returned row shows when value was returned (PD-D41), so Net = Returned + Paid + Due, in A4 and thermal', () => {
    const totals = { taxable: 1000, tax: 50, billDiscount: 0, charges: 0, net: 1050, paid: 400, due: 335, returned: 315 };
    for (const text of [a4(doc({ totals })), thermal(doc({ totals }))]) {
      expect(text).toContain('Returned');
      expect(text).toContain('315.00');
    }
    for (const text of [a4(doc()), thermal(doc())]) expect(text).not.toContain('Returned');
  });

  it('money uses the document currency symbol and decimals', () => {
    const t = a4(doc());
    expect(t).toContain('$1,050.00');
    expect(thermal(doc({ format: 'T80', currency: { ...usd, decimals: 0 } }))).toContain('$1,050');
  });

  it('challan and voucher literals match the backend PDF data (P3)', () => {
    const challan = doc({
      documentType: 'stock-transfer', title: 'Delivery Challan – Stock Transfer', layout: 'Challan', party: { label: 'Consignee', name: 'Kochi Store', addressLines: [] },
      meta: { ...doc().meta, details: [{ label: 'Vehicle', value: 'KL-07-AB-1234' }] },
      columns: { hsn: true, mrp: false, discount: false, youSaved: false, value: false },
    });
    const text = a4(challan);
    expect(text).toContain('Delivery Challan – Stock Transfer');
    expect(text).toContain('Vehicle: KL-07-AB-1234');
    expect(text).toContain('10 BAG');
    expect(text).not.toContain('Total value');
    expect(text).not.toContain('Taxable');
    const voucher = a4(doc({ documentType: 'expense', title: 'Expense Voucher', layout: 'Voucher', party: null, amountInWords: 'One Thousand Fifty Dollars Only' }));
    expect(voucher).toContain('Expense Voucher');
    expect(voucher).toContain('Particulars');
    expect(voucher).toContain('Amount in words: One Thousand Fifty Dollars Only');
  });
});
