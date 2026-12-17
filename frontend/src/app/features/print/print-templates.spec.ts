import { TestBed } from '@angular/core/testing';
import { A4Invoice } from './a4-invoice';
import type { PrintDocumentDto } from './print.models';
import { ThermalReceipt } from './thermal-receipt';

const fixture_ = (o: Partial<PrintDocumentDto> = {}): PrintDocumentDto => ({
  documentType: 'sales-invoice', format: 'A4', title: 'Tax Invoice', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: ['1 Main Road'], gstin: '29ABCDE1234F1Z5', phone: '99999', registrationType: 'Regular', logoId: null },
  party: { label: 'Customer', name: 'Acme Traders', addressLines: ['2 Side St'], gstin: '29AAAAA0000A1Z5', placeOfSupply: 'Karnataka' },
  meta: { number: 'INV-1', date: '2026-12-04', branchName: 'Main', references: [], createdBy: 'alexa' },
  lines: [{ sn: 1, name: 'Pen box with a very long product name that must wrap fully', hsn: '9608', enteredQty: 2, unitCode: 'BOX', rate: 120, discount: 0, taxableValue: 240, taxRate: 18, taxAmount: 43.2, lineTotal: 283.2 }],
  taxSummary: [{ componentCode: 'GST', rate: 18, taxable: 240, tax: 43.2 }],
  totals: { taxable: 240, tax: 43.2, billDiscount: 0, charges: 0, net: 283.2, paid: 283.2, due: 0 },
  currency: { code: 'INR', symbol: '₹', rate: 1, decimals: 2, baseCode: 'INR' }, amountInWords: 'Two Hundred Eighty Three Rupees Only',
  columns: { hsn: true, mrp: false, discount: false, youSaved: false }, ...o,
});

function a4(doc: PrintDocumentDto) {
  TestBed.configureTestingModule({ imports: [A4Invoice] });
  const f = TestBed.createComponent(A4Invoice);
  f.componentRef.setInput('doc', doc);
  f.detectChanges();
  return f.nativeElement as HTMLElement;
}
function thermal(doc: PrintDocumentDto, widthMm: 80 | 112) {
  TestBed.configureTestingModule({ imports: [ThermalReceipt] });
  const f = TestBed.createComponent(ThermalReceipt);
  f.componentRef.setInput('doc', doc);
  f.componentRef.setInput('widthMm', widthMm);
  f.detectChanges();
  return f.nativeElement as HTMLElement;
}

describe('print templates', () => {
  it('prints the Powered by Sellora line only when poweredBy is set (teal mark on A4, black on thermal)', () => {
    const on = a4(fixture_({ poweredBy: true }));
    expect(on.querySelector('[data-testid="powered-by"]')?.textContent).toContain('Powered by Sellora');
    expect(on.querySelector('[data-testid="powered-by"] rect')?.getAttribute('fill')).toBe('#0d7f8c');
    TestBed.resetTestingModule();
    expect(a4(fixture_()).querySelector('[data-testid="powered-by"]')).toBeNull();
    TestBed.resetTestingModule();
    const roll = thermal(fixture_({ format: 'T80', poweredBy: true }), 80);
    expect(roll.querySelector('[data-testid="powered-by"] rect')?.getAttribute('fill')).toBe('#000');
  });

  it('shows entered qty with unit code (AC2) on A4 and thermal', () => {
    expect(a4(fixture_()).querySelector('.inv-lines tbody')?.textContent).toContain('2 BOX');
    TestBed.resetTestingModule();
    expect(thermal(fixture_({ format: 'T80' }), 80).querySelector('.lines')?.textContent).toContain('2 BOX');
  });

  it('hides the HSN column when the flag is off and shows it when on', () => {
    expect(a4(fixture_()).querySelector('.col-hsn')).not.toBeNull();
    TestBed.resetTestingModule();
    expect(a4(fixture_({ columns: { hsn: false, mrp: false, discount: false, youSaved: false } })).querySelector('.col-hsn')).toBeNull();
  });

  it('shows the REPRINT banner only when isReprint', () => {
    expect(a4(fixture_({ isReprint: true })).textContent).toContain('DUPLICATE / REPRINT');
    TestBed.resetTestingModule();
    expect(a4(fixture_()).textContent).not.toContain('REPRINT');
  });

  it('shows the CANCELLED watermark only when isCancelled', () => {
    expect(a4(fixture_({ isCancelled: true })).querySelector('.watermark')?.textContent).toContain('CANCELLED');
    TestBed.resetTestingModule();
    expect(a4(fixture_()).querySelector('.watermark')).toBeNull();
  });

  it('renders one page per copy label', () => {
    const el = a4(fixture_({ copyLabels: ['Original for Recipient', 'Duplicate for Transporter', 'Triplicate for Supplier'] }));
    expect(el.querySelectorAll('.inv-page')).toHaveLength(3);
    expect(el.textContent).toContain('Triplicate for Supplier');
  });

  it('applies the thermal width class and @page size', () => {
    const el = thermal(fixture_({ format: 'T112' }), 112);
    expect(el.querySelector('.thermal-page')?.classList.contains('thermal-w112')).toBe(true);
    expect(document.head.querySelector('style[data-print-page]')?.textContent).toContain('112mm auto');
    TestBed.resetTestingModule();
    expect(thermal(fixture_(), 80).querySelector('.thermal-page')?.classList.contains('thermal-w80')).toBe(true);
  });

  it('omits the party block when absent and renders the title', () => {
    const el = thermal(fixture_({ party: null }), 80);
    expect(el.querySelector('.party')).toBeNull();
    expect(el.textContent).toContain('Tax Invoice');
  });

  describe('P2 contract (PD-D39)', () => {
    const usd = { code: 'USD', symbol: '$', rate: 83.1, decimals: 3, baseCode: 'INR' };
    const p2 = fixture_({
      party: { label: 'Supplier', name: 'Acme Supplies', addressLines: [] },
      meta: { number: 'GRN-1', date: '2026-12-04', branchName: 'Main', createdBy: 'a', references: [{ type: 'Original invoice', number: 'INV-1', date: '2026-12-01' }, { type: 'Supplier invoice', number: 'S-9', date: null }] },
      currency: usd,
      totals: { taxable: 240, tax: 43.2, billDiscount: 0, charges: 0, net: 283.2, paid: 0, due: 0 },
    });

    it('A4: party label, references, exchange rate, 3-decimal money, Paid/Due hidden', () => {
      const t = a4(p2).textContent!;
      expect(t).toContain('Supplier');
      expect(t).not.toContain('Bill to');
      expect(t).toContain('Original invoice: INV-1 (01-12-2026)');
      expect(t).toContain('Supplier invoice: S-9');
      expect(t).not.toContain('S-9 (');
      expect(t).toContain('Exchange rate: 1 USD = 83.10 INR');
      expect(t).toContain('$283.200');
      expect(t).not.toContain('Paid');
      expect(t).not.toContain('Due');
    });

    it('thermal: party label, references, exchange rate, 3-decimal money, Paid/Due hidden', () => {
      const t = thermal({ ...p2, format: 'T80' }, 80).textContent!;
      expect(t).toContain('Supplier:');
      expect(t).not.toContain('Bill to');
      expect(t).toContain('Original invoice: INV-1 (01-12-2026)');
      expect(t).toContain('Exchange rate: 1 USD = 83.10 INR');
      expect(t).toContain('$283.200');
      expect(t).not.toContain('Paid');
      expect(t).not.toContain('Due');
    });

    it('no exchange-rate line in base currency; Paid/Due show when non-zero', () => {
      const base = fixture_({ totals: { taxable: 240, tax: 43.2, billDiscount: 0, charges: 0, net: 283.2, paid: 100, due: 183.2 } });
      const el = a4(base);
      expect(el.textContent).not.toContain('Exchange rate');
      expect(el.textContent).toContain('Paid');
      expect(el.textContent).toContain('Due');
      expect(el.textContent).toContain('Customer');
    });
  });
});

describe('print templates: price level (R3b)', () => {
  const withLevel = () => fixture_({ meta: { number: 'INV-1', date: '2026-12-04', branchName: 'Main', references: [], createdBy: 'alexa', details: [{ label: 'Price level', value: 'Wholesale' }] } });

  it('shows the level on A4 and thermal when the server sends it', () => {
    expect(a4(withLevel()).textContent).toContain('Price level: Wholesale');
    TestBed.resetTestingModule();
    expect(thermal(withLevel(), 80).textContent).toContain('Price level: Wholesale');
  });

  it('shows nothing when the server sends no detail', () => {
    expect(a4(fixture_()).textContent).not.toContain('Price level');
    TestBed.resetTestingModule();
    expect(thermal(fixture_(), 80).textContent).not.toContain('Price level');
  });
});
