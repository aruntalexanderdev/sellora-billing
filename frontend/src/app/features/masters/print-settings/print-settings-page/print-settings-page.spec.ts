import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ContextService } from '../../../../core/context/context.service';
import { ConfirmDialogService } from '../../../../shared/ui/confirm-dialog/confirm-dialog.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { CashBankService } from '../../../accounts/cash-bank/cash-bank.service';
import { PrintService } from '../../../print/print.service';
import type { EffectivePrintSettings, PrintSettingsList, PrintSettingsRow } from '../print-settings.models';
import { PrintSettingsService } from '../print-settings.service';
import { PrintSettingsPage } from './print-settings-page';

const row = (o: Partial<PrintSettingsRow> = {}): PrintSettingsRow => ({
  id: null, branchId: null, headerLines: null, footerText: null, termsText: null, signatureLabel: null, bankAccountName: null, bankName: null, bankAccountNumber: null,
  bankIfsc: null, bankBranchName: null, upiFinancialAccountId: null, logoId: null, logoSha256: null, showLogo: null, showBankDetails: null, showUpiQr: null, showHsn: null,
  showDiscount: null, showYouSaved: null, showSignature: null, showTerms: null, challanShowValue: null, updatedAt: null, documentTypes: [], ...o,
});
const EFFECTIVE = { footerText: 'Thanks', showHsn: true, documentTypes: [{ documentType: 'SalesInvoice', defaultFormat: 'T80', copies: 1, copyLabelsEnabled: true }] } as unknown as EffectivePrintSettings;

function setup(list: PrintSettingsList = { company: row({ id: 'c', footerText: 'Thanks', showYouSaved: false }), branches: [] }, over: { save?: () => unknown; upload?: () => unknown } = {}) {
  const svc = {
    list: vi.fn(() => of(list)),
    effective: vi.fn(() => of(EFFECTIVE)),
    save: vi.fn(over.save ?? (() => of(row({ id: 'c' })))),
    resetBranch: vi.fn(() => of(undefined)),
    uploadLogo: vi.fn(over.upload ?? (() => of({ logoId: 'l1', sha256: 'x' }))),
    deleteLogo: vi.fn(() => of(undefined)),
  };
  const ask = vi.fn(() => Promise.resolve(true));
  TestBed.configureTestingModule({
    imports: [PrintSettingsPage],
    providers: [
      { provide: PrintSettingsService, useValue: svc },
      { provide: PrintService, useValue: { logo: () => of(new Blob()) } },
      { provide: CashBankService, useValue: { options: () => of([{ id: 'u1', name: 'HDFC', kind: 'Bank', hasUpiVpa: true }, { id: 'u2', name: 'Cash', kind: 'Cash' }, { id: 'u3', name: 'SBI', kind: 'Bank', hasUpiVpa: false }]) } },
      { provide: ContextService, useValue: { allowedBranches: () => [{ id: 'b1', code: 'N', name: 'North', isPrimary: true, isDefault: true }] } },
      { provide: ToastService, useValue: { show: vi.fn() } },
      { provide: ConfirmDialogService, useValue: { ask } },
    ],
  });
  URL.createObjectURL = vi.fn(() => 'blob:x');
  URL.revokeObjectURL = vi.fn();
  const fixture = TestBed.createComponent(PrintSettingsPage);
  fixture.detectChanges();
  return { fixture, c: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, svc, ask };
}
const sel = (el: HTMLElement, id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLSelectElement;

describe('PrintSettingsPage', () => {
  it('loads the company row with tri-state values and lists only VPA bank accounts for UPI', () => {
    const { c, el } = setup();
    expect(c.form.controls.footerText.value).toBe('Thanks');
    expect(sel(el, 'ps-showYouSaved').value).toBe('off');
    expect(sel(el, 'ps-showHsn').value).toBe('inherit');
    expect(Array.from(sel(el, 'ps-upi').options).map((o) => o.value)).toEqual(['', 'u1']);
    expect(el.querySelector('[data-testid="ps-effective"]')?.textContent).toContain('Thanks');
    expect(el.textContent).not.toMatch(/MRP/i);
  });

  it('saves the company level with null for Inherit and a real false for Off', () => {
    const { c, svc } = setup();
    c.form.controls.showHsn.setValue('on');
    c.submit();
    const [branch, body] = svc.save.mock.calls[0] as unknown as [string | null, Record<string, unknown>];
    expect(branch).toBeNull();
    expect(body).toMatchObject({ showHsn: true, showYouSaved: false, showDiscount: null, footerText: 'Thanks' });
  });

  it('limits the default format to the allowed formats of the document type', () => {
    const { el } = setup();
    expect(Array.from(sel(el, 'ps-format-SalesInvoice').options).map((o) => o.value)).toEqual(['', 'T80', 'T112', 'A4', 'A5']);
    expect(Array.from(sel(el, 'ps-format-Purchase').options).map((o) => o.value)).toEqual(['', 'A4', 'A5']);
    expect(Array.from(sel(el, 'ps-copies-SalesInvoice').options).map((o) => o.value)).toEqual(['', '1', '2', '3']);
  });

  it('blocks an over-long terms text client-side', () => {
    const { c, svc } = setup();
    c.form.controls.termsText.setValue('x'.repeat(2001));
    c.submit();
    expect(svc.save).not.toHaveBeenCalled();
  });

  it('maps a server field error onto its control and other errors into the banner', () => {
    const err = new HttpErrorResponse({ status: 400, error: { title: 'x', errors: { FooterText: ['Too long.'], Copies: ['Copies must be between 1 and 3.'] } } });
    const { c, fixture, el } = setup(undefined, { save: () => throwError(() => err) });
    c.submit();
    fixture.detectChanges();
    expect(c.form.controls.footerText.errors).toEqual({ server: 'Too long.' });
    expect(el.querySelector('[data-testid="ps-error"]')?.textContent).toContain('Copies must be between 1 and 3.');
  });

  it('branch tab edits the branch override (PUT branch) and Reset sends DELETE after confirmation', async () => {
    const list: PrintSettingsList = { company: row({ id: 'c' }), branches: [row({ id: 'r', branchId: 'b1', footerText: 'North footer' })] };
    const { c, fixture, svc, el } = setup(list);
    await c.selectTab('branch');
    fixture.detectChanges();
    expect(c.branchId()).toBe('b1');
    expect(c.form.controls.footerText.value).toBe('North footer');
    expect(svc.effective).toHaveBeenLastCalledWith('b1');
    expect(sel(el, 'ps-showHsn').options[0].textContent).toContain('Inherit (company)');
    c.submit();
    expect((svc.save.mock.calls[0] as unknown[])[0]).toBe('b1');
    await c.resetBranch();
    expect(svc.resetBranch).toHaveBeenCalledWith('b1');
  });

  it('rejects a bad logo client-side without calling the API, and uploads a valid one', () => {
    const { c, fixture, svc, el } = setup();
    const pick = (file: File) => {
      const input = el.querySelector('[data-testid="ps-logo-file"]') as HTMLInputElement;
      Object.defineProperty(input, 'files', { value: [file], configurable: true });
      input.dispatchEvent(new Event('change'));
      fixture.detectChanges();
    };
    pick(new File([new Uint8Array(600 * 1024)], 'big.png', { type: 'image/png' }));
    expect(svc.uploadLogo).not.toHaveBeenCalled();
    expect(c.logoError()).toContain('512 KB');
    pick(new File([new Uint8Array(10)], 'ok.png', { type: 'image/png' }));
    expect(svc.uploadLogo).toHaveBeenCalledWith(null, expect.any(File));
  });
  it('switching tab with unsaved edits asks first: Cancel keeps the tab and the edits, Discard switches', async () => {
    const list: PrintSettingsList = { company: row({ id: 'c', footerText: 'Thanks' }), branches: [row({ id: 'r', branchId: 'b1', footerText: 'North footer' })] };
    const { c, ask } = setup(list);
    c.form.controls.footerText.setValue('edited');
    c.form.markAsDirty();
    expect(c.hasUnsavedChanges()).toBe(true);

    ask.mockImplementationOnce(() => Promise.resolve(false));
    await c.selectTab('branch');
    expect(ask).toHaveBeenCalledTimes(1);
    expect(c.tab()).toBe('company');
    expect(c.form.controls.footerText.value).toBe('edited');

    ask.mockImplementationOnce(() => Promise.resolve(true));
    await c.selectTab('branch');
    expect(c.tab()).toBe('branch');
    expect(c.form.controls.footerText.value).toBe('North footer');
  });

  it('switching tab with a clean form does not ask', async () => {
    const list: PrintSettingsList = { company: row({ id: 'c' }), branches: [row({ id: 'r', branchId: 'b1' })] };
    const { c, ask } = setup(list);
    expect(c.hasUnsavedChanges()).toBe(false);
    await c.selectTab('branch');
    expect(ask).not.toHaveBeenCalled();
    expect(c.tab()).toBe('branch');
  });
});
