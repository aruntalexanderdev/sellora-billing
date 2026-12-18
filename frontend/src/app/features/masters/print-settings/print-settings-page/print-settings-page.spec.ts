import { signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { NEVER, of, throwError } from 'rxjs';
import { ContextService } from '../../../../core/context/context.service';
import { AiAssistTracker } from '../../../../shared/ai/ai-assist-tracker';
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
/** System defaults (company tab) / company effective (branch tab) as the inherited endpoint returns them. */
const INHERITED = {
  footerText: null, signatureLabel: null, upiFinancialAccountId: null, showLogo: true, showHsn: true, showYouSaved: false, showPoweredBy: true, challanShowValue: true,
  documentTypes: [{ documentType: 'SalesInvoice', defaultFormat: 'T80', copies: 1, copyLabelsEnabled: true }, { documentType: 'Purchase', defaultFormat: 'A4', copies: 2, copyLabelsEnabled: false }],
} as unknown as EffectivePrintSettings;

function setup(list: PrintSettingsList = { company: row({ id: 'c', footerText: 'Thanks', showYouSaved: false }), branches: [] }, over: { save?: () => unknown; upload?: () => unknown } = {}) {
  const svc = {
    list: vi.fn(() => of(list)),
    effective: vi.fn(() => of(EFFECTIVE)),
    inherited: vi.fn((branchId: string | null) => of(branchId ? { ...INHERITED, footerText: 'Company footer', showHsn: false } : INHERITED)),
    preview: vi.fn(() => NEVER),
    previewPdf: vi.fn(() => NEVER),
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
      { provide: ContextService, useValue: { contextVersion: signal(0).asReadonly(), allowedBranches: () => [{ id: 'b1', code: 'N', name: 'North', isPrimary: true, isDefault: true }] } },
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
    expect(sel(el, 'ps-showMrp').value).toBe('inherit');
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
    expect(sel(el, 'ps-showHsn').options[0].textContent).toContain('Inherit (company: Off)');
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
    // Item 4: a valid pick is shown in the header mock-up first; nothing is uploaded until confirmed.
    expect(svc.uploadLogo).not.toHaveBeenCalled();
    expect(el.querySelector('[data-testid="ps-logo-pending-img"]')).not.toBeNull();
    c.confirmLogo();
    expect(svc.uploadLogo).toHaveBeenCalledWith(null, expect.any(File));
    expect(c.pendingLogo()).toBeNull();
  });

  it('cancelling a picked logo uploads nothing and frees the preview URL', () => {
    const { c, svc } = setup();
    const input = document.createElement('input');
    Object.defineProperty(input, 'files', { value: [new File([new Uint8Array(10)], 'ok.png', { type: 'image/png' })] });
    c.onLogoPicked({ target: input } as unknown as Event);
    expect(c.pendingLogo()).not.toBeNull();
    c.cancelLogo();
    expect(c.pendingLogo()).toBeNull();
    expect(svc.uploadLogo).not.toHaveBeenCalled();
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:x');
  });

  it('labels every Default option with the value it stands for (company: system defaults)', () => {
    const { el } = setup();
    expect(sel(el, 'ps-showYouSaved').options[0].textContent?.trim()).toBe('Default (Off)');
    expect(sel(el, 'ps-showPoweredBy').options[0].textContent?.trim()).toBe('Default (On)');
    expect(sel(el, 'ps-format-SalesInvoice').options[0].textContent?.trim()).toBe('Default (T80)');
    expect(sel(el, 'ps-copies-Purchase').options[0].textContent?.trim()).toBe('Default (2)');
    expect(sel(el, 'ps-labels-SalesInvoice').options[0].textContent?.trim()).toBe('Default (On)');
    expect((el.querySelector('#ps-signature') as HTMLInputElement).placeholder).toBe('Blank = default: Authorised Signatory');
    expect((el.querySelector('#ps-header') as HTMLTextAreaElement).placeholder).toBe('Blank = none');
  });

  it('branch tab shows the company value in placeholders, marks overrides and resets one field', async () => {
    const list: PrintSettingsList = { company: row({ id: 'c' }), branches: [row({ id: 'r', branchId: 'b1', footerText: 'North footer', showHsn: true })] };
    const { c, fixture, el } = setup(list);
    await c.selectTab('branch');
    fixture.detectChanges();
    expect((el.querySelector('#ps-header') as HTMLTextAreaElement).placeholder).toBe('Blank = inherit (company has none)');
    expect(el.querySelector('[data-testid="ps-override-count"]')?.textContent).toContain('2 overrides');
    (el.querySelector('[data-testid="ps-reset-footerText"]') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(c.form.controls.footerText.value).toBe('');
    expect(c.form.dirty).toBe(true);
    expect((el.querySelector('#ps-footer') as HTMLTextAreaElement).placeholder).toBe('Blank = inherit: Company footer');
    expect(el.querySelector('[data-testid="ps-reset-footerText"]')).toBeNull();
    c.resetField('showHsn');
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="ps-override-count"]')?.textContent).toContain('0 overrides');
  });

  it('resets one document type row on the branch tab', async () => {
    const list: PrintSettingsList = { company: row({ id: 'c' }), branches: [row({ id: 'r', branchId: 'b1', documentTypes: [{ documentType: 'Purchase', defaultFormat: 'A5', copies: 2, copyLabelsEnabled: null }] })] };
    const { c, fixture, el } = setup(list);
    await c.selectTab('branch');
    fixture.detectChanges();
    (el.querySelector('[data-testid="ps-reset-row-Purchase"]') as HTMLButtonElement).click();
    expect(c.form.getRawValue().documentTypes.find((d) => d.documentType === 'Purchase')).toMatchObject({ defaultFormat: '', copies: '', copyLabels: 'inherit' });
  });

  it('shows Not used for document types without copy labels and never sends their toggle', () => {
    const { c, el, svc } = setup();
    for (const type of ['Shipment', 'StockAdjustment', 'Expense']) {
      expect(sel(el, 'ps-labels-' + type)).toBeNull();
      expect(el.querySelector(`[data-testid="ps-labels-${type}-na"]`)?.textContent).toContain('Not used');
    }
    expect(sel(el, 'ps-labels-Consignment')).not.toBeNull();
    c.submit();
    const body = (svc.save.mock.calls[0] as unknown as [string | null, { documentTypes: { documentType: string }[] }])[1];
    expect(body.documentTypes.map((d) => d.documentType)).not.toContain('Shipment');
  });

  it('shows who changed the level last, and a hint for a level that was never saved', async () => {
    const list: PrintSettingsList = { company: row({ id: 'c', updatedAt: '2026-12-10T09:15:00Z', updatedByName: 'Ravi Krishnan' }), branches: [] };
    const { c, fixture, el } = setup(list);
    expect(el.querySelector('[data-testid="ps-last-changed"]')?.textContent).toMatch(/Last changed by Ravi Krishnan on \d\d-12-2026/);
    await c.selectTab('branch');
    fixture.detectChanges();
    expect(el.querySelector('[data-testid="ps-last-changed"]')?.textContent).toContain('no overrides yet');
  });

  it('sends Powered by Sellora as a tri-state like the other toggles', () => {
    const { c, svc } = setup(undefined);
    c.form.controls.showPoweredBy.setValue('off');
    c.submit();
    expect((svc.save.mock.calls[0] as unknown as [null, Record<string, unknown>])[1]).toMatchObject({ showPoweredBy: false });
  });

  it('feeds the unsaved form to the preview and warns before the tab closes with unsaved edits', () => {
    const { c } = setup();
    c.form.controls.footerText.setValue('Draft');
    c.form.markAsDirty();
    expect(c.previewSettings().footerText).toBe('Draft');
    const event = new Event('beforeunload', { cancelable: true }) as BeforeUnloadEvent;
    c.onBeforeUnload(event);
    expect(event.defaultPrevented).toBe(true);
    const clean = new Event('beforeunload', { cancelable: true }) as BeforeUnloadEvent;
    c.form.markAsPristine();
    c.onBeforeUnload(clean);
    expect(clean.defaultPrevented).toBe(false);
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

describe('PrintSettingsPage AI assist payload', () => {
  const bodyOf = (svc: ReturnType<typeof setup>['svc'], i = 0) => (svc.save.mock.calls[i] as unknown as [string | null, Record<string, unknown>])[1];

  it('company save: sends aiAssistedFields after an accepted suggestion and omits it when none', () => {
    const { fixture, c, svc } = setup();
    c.submit();
    expect(bodyOf(svc, 0)).not.toHaveProperty('aiAssistedFields');
    const tracker = fixture.debugElement.injector.get(AiAssistTracker);
    tracker.mark('footerText', 'CorrectEnglish', 'en');
    tracker.mark('termsText', 'Shorter'); // blank terms: not sent
    c.form.controls.footerText.setValue('Thank you for shopping.');
    c.submit();
    expect(bodyOf(svc, 1)['aiAssistedFields']).toEqual([{ field: 'footerText', mode: 'CorrectEnglish', language: 'en' }]);
    expect(tracker.count()).toBe(0);
  });

  it('branch save: sends the header marker, and switching level clears markers', async () => {
    const { fixture, c, svc } = setup({ company: row({ id: 'c' }), branches: [] });
    const tracker = fixture.debugElement.injector.get(AiAssistTracker);
    tracker.mark('headerLines', 'Shorter');
    await c.selectTab('branch');
    expect(tracker.count()).toBe(0);
    c.form.controls.headerLines.setValue('North branch');
    tracker.mark('headerLines', 'Shorter');
    c.submit();
    const [branch, body] = svc.save.mock.calls[0] as unknown as [string | null, Record<string, unknown>];
    expect(branch).toBe('b1');
    expect(body['aiAssistedFields']).toEqual([{ field: 'headerLines', mode: 'Shorter' }]);
  });
});
