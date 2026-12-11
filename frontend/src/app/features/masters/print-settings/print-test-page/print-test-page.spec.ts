import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import type { PrintDocumentDto } from '../../../print/print.models';
import { PrintService } from '../../../print/print.service';
import { PRINT_TEST_KEY_PREFIX } from '../print-settings-preview/print-settings-preview';
import { PrintSettingsService } from '../print-settings.service';
import { PrintTestPage } from './print-test-page';

const DOC = {
  documentType: 'sales-invoice', format: 'T80', title: 'Tax Invoice', copyLabels: [], copyNo: 1, isReprint: false, isCancelled: false,
  seller: { name: 'Sellora Mart', addressLines: [], registrationType: 'Regular', logoId: null },
  meta: { number: 'SAMPLE-0001', date: '2026-12-11', branchName: 'Main', references: [], createdBy: 'Sample user' },
  lines: [], taxSummary: [], totals: { taxable: 0, tax: 0, billDiscount: 0, charges: 0, net: 0, paid: 0, due: 0 },
  currency: { code: 'INR', symbol: '₹', rate: 1, decimals: 2, baseCode: 'INR' }, amountInWords: '', columns: { hsn: true, mrp: false, discount: false, youSaved: false },
} as PrintDocumentDto;

function setup(key: string) {
  const preview = vi.fn(() => of(DOC));
  TestBed.configureTestingModule({
    imports: [PrintTestPage],
    providers: [
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap({ key }) } } },
      { provide: PrintSettingsService, useValue: { preview } },
      { provide: PrintService, useValue: { logo: () => of(new Blob()) } },
    ],
  });
  const fixture = TestBed.createComponent(PrintTestPage);
  fixture.detectChanges();
  return { fixture, el: fixture.nativeElement as HTMLElement, preview };
}

describe('PrintTestPage', () => {
  it('builds the sample from the handed-over request once, removes it, and renders the receipt', () => {
    const request = { branchId: null, documentType: 'SalesInvoice', format: 'T80', settings: { footerText: 'Hi' } };
    localStorage.setItem(PRINT_TEST_KEY_PREFIX + 'k1', JSON.stringify({ at: Date.now(), request }));
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const { el, preview } = setup('k1');
    expect(preview).toHaveBeenCalledWith(request);
    expect(localStorage.getItem(PRINT_TEST_KEY_PREFIX + 'k1')).toBeNull();
    expect(el.querySelector('app-thermal-receipt')).not.toBeNull();
    print.mockRestore();
  });

  it('ignores a handoff older than five minutes', () => {
    localStorage.setItem(PRINT_TEST_KEY_PREFIX + 'old', JSON.stringify({ at: Date.now() - 6 * 60_000, request: {} }));
    const { el, preview } = setup('old');
    expect(preview).not.toHaveBeenCalled();
    expect(localStorage.getItem(PRINT_TEST_KEY_PREFIX + 'old')).toBeNull();
    expect(el.querySelector('[data-testid="print-test-error"]')?.textContent).toContain('expired');
  });

  it('says the page expired when there is no handed-over request (reload, or opened twice)', () => {
    const { el, preview } = setup('missing');
    expect(preview).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="print-test-error"]')?.textContent).toContain('expired');
  });
});
