import { TestBed } from '@angular/core/testing';
import { A4Invoice } from './a4-invoice';
import type { PrintDocumentDto } from './print.models';
import { ThermalReceipt } from './thermal-receipt';

const fixture_ = (o: Partial<PrintDocumentDto> = {}): PrintDocumentDto => ({
  documentType: 'sales-invoice', format: 'A4', title: 'Tax Invoice', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: ['1 Main Road'], gstin: '29ABCDE1234F1Z5', phone: '99999', registrationType: 'Regular', logoId: null },
  party: { name: 'Acme Traders', addressLines: ['2 Side St'], gstin: '29AAAAA0000A1Z5', placeOfSupply: 'Karnataka' },
  meta: { number: 'INV-1', date: '2026-12-04', branchName: 'Main', createdBy: 'alexa' },
  lines: [{ sn: 1, name: 'Pen box with a very long product name that must wrap fully', hsn: '9608', enteredQty: 2, unitCode: 'BOX', rate: 120, discount: 0, taxableValue: 240, taxRate: 18, taxAmount: 43.2, lineTotal: 283.2 }],
  taxSummary: [{ componentCode: 'GST', rate: 18, taxable: 240, tax: 43.2 }],
  totals: { taxable: 240, tax: 43.2, billDiscount: 0, charges: 0, net: 283.2, paid: 283.2, due: 0 },
  currency: { code: 'INR', symbol: '₹', rate: 1 }, amountInWords: 'Two Hundred Eighty Three Rupees Only',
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
});
