import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../../core/auth/auth.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { CurrenciesService } from '../../../administration/currencies/currencies.service';
import type { BusinessSettings } from '../settings.models';
import { GeoService } from '../../../../shared/geo/geo.service';
import { SettingsService } from '../settings.service';
import { SettingsPage } from './settings-page';

const settings = (over: Partial<BusinessSettings> = {}): BusinessSettings => ({
  id: 's', businessName: 'Acme', addressLine: null, city: null, state: null, gstin: null, phone: null, email: null, invoicePrefix: 'INV',
  baseCurrencyId: 'cur', baseCurrencyCode: 'INR', baseCurrencySymbol: '₹', companyId: 'co', receiptPostingMode: 'Direct', receiptSeparationOfDuties: false, sellingPricesIncludeTax: true, maxBillDiscountPercent: null, transferApprovalSeparationOfDuties: true, countryId: null, countryName: null, stateId: null, stateName: null, ...over,
});

function render(s: BusinessSettings, update = vi.fn(() => of(s)), canEdit = true) {
  TestBed.configureTestingModule({
    imports: [SettingsPage],
    providers: [
      { provide: SettingsService, useValue: { get: () => of(s), update } },
      { provide: CurrenciesService, useValue: { list: () => of([{ id: 'cur', code: 'INR', name: 'Rupee', isActive: true }]) } },
      { provide: AuthService, useValue: { hasPermission: () => canEdit } },
      { provide: ToastService, useValue: { show: vi.fn() } },
      { provide: GeoService, useValue: { lookupCountries: () => of([{ id: 'in', code: 'IN', name: 'India' }]), lookupStates: () => of([{ id: 'kl', countryId: 'in', code: 'KL', name: 'Kerala', gstStateCode: '32' }]) } },
    ],
  });
  const fixture = TestBed.createComponent(SettingsPage);
  fixture.detectChanges();
  return { fixture, el: fixture.nativeElement as HTMLElement, update };
}

describe('SettingsPage receipt approval (FI-D39)', () => {
  it('loads the policy into the form and explains that a change only affects later receipts', () => {
    const { el } = render(settings({ receiptPostingMode: 'SupervisorApproval', receiptSeparationOfDuties: true }));
    expect((el.querySelector('[data-testid="receipt-posting-mode"]') as HTMLSelectElement).value).toBe('SupervisorApproval');
    expect((el.querySelector('[data-testid="receipt-separation"]') as HTMLInputElement).checked).toBe(true);
    expect(el.querySelector('[data-testid="receipt-policy-help"]')?.textContent).toMatch(/only to receipts recorded afterwards/i);
  });

  it('defaults to Direct without separation when the API omits the fields', () => {
    const { fixture } = render({ ...settings(), receiptPostingMode: undefined, receiptSeparationOfDuties: undefined } as unknown as BusinessSettings);
    expect(fixture.componentInstance.form.getRawValue()).toMatchObject({ receiptPostingMode: 'Direct', receiptSeparationOfDuties: false });
  });

  it('saves the chosen policy in the PUT body', () => {
    const { fixture, update } = render(settings());
    fixture.componentInstance.form.patchValue({ receiptPostingMode: 'SupervisorApproval', receiptSeparationOfDuties: true });
    fixture.componentInstance.submit();
    expect(update).toHaveBeenCalledWith(expect.objectContaining({ receiptPostingMode: 'SupervisorApproval', receiptSeparationOfDuties: true, businessName: 'Acme' }));
  });

  it('loads and saves the transfer approval maker-checker setting (on when the API omits it)', () => {
    const omitted = render({ ...settings(), transferApprovalSeparationOfDuties: undefined } as unknown as BusinessSettings);
    expect(omitted.fixture.componentInstance.form.getRawValue().transferApprovalSeparationOfDuties).toBe(true);
    TestBed.resetTestingModule();

    const { fixture, update, el } = render(settings({ transferApprovalSeparationOfDuties: true }));
    expect((el.querySelector('[data-testid="transfer-approval-separation"]') as HTMLInputElement).checked).toBe(true);
    fixture.componentInstance.form.patchValue({ transferApprovalSeparationOfDuties: false });
    fixture.componentInstance.submit();
    expect(update).toHaveBeenCalledWith(expect.objectContaining({ transferApprovalSeparationOfDuties: false }));
  });

  it('sends the two-level approval threshold, and an emptied field as a clear', () => {
    const { fixture, update } = render(settings({ transferRequesterApprovalThreshold: 50000 }));
    expect(fixture.componentInstance.form.getRawValue().transferRequesterApprovalThreshold).toBe(50000);
    fixture.componentInstance.form.patchValue({ transferRequesterApprovalThreshold: 25000 });
    expect(fixture.componentInstance.buildRequest()).toMatchObject({ transferRequesterApprovalThreshold: 25000 });
    expect(fixture.componentInstance.buildRequest().clearTransferRequesterApprovalThreshold).toBeUndefined();
    fixture.componentInstance.form.patchValue({ transferRequesterApprovalThreshold: null });
    const cleared = fixture.componentInstance.buildRequest();
    expect(cleared.clearTransferRequesterApprovalThreshold).toBe(true);
    expect(cleared.transferRequesterApprovalThreshold).toBeUndefined();
    void update;
  });

  it('maps a server error on receiptPostingMode onto the control', () => {
    const err = new HttpErrorResponse({ status: 400, error: { title: 'x', errors: { ReceiptPostingMode: ['Choose Direct or SupervisorApproval.'] } } });
    const { fixture, el } = render(settings(), vi.fn(() => throwError(() => err)));
    fixture.componentInstance.submit();
    fixture.detectChanges();
    expect(fixture.componentInstance.form.controls.receiptPostingMode.errors?.['server']).toBe('Choose Direct or SupervisorApproval.');
    expect(el.textContent).toContain('Choose Direct or SupervisorApproval.');
  });

  it('is read-only without Masters.Edit', () => {
    const { fixture } = render(settings(), undefined, false);
    expect(fixture.componentInstance.form.disabled).toBe(true);
  });

  it('PUT posts countryId/stateId and no legacy state (D6, D22)', () => {
    const { fixture, update } = render(settings({ countryId: 'in', countryName: 'India', stateId: 'kl', stateName: 'Kerala' }));
    fixture.componentInstance.submit();
    const body = (update.mock.calls[0] as unknown[])[0] as Record<string, unknown>;
    expect(body).toMatchObject({ countryId: 'in', stateId: 'kl' });
    expect('state' in body).toBe(false);
  });

  it('clearing the country posts null links', () => {
    const { fixture, update } = render(settings({ countryId: 'in', countryName: 'India', stateId: 'kl', stateName: 'Kerala' }));
    fixture.componentInstance.form.patchValue({ countryId: '', stateId: 'kl' });
    fixture.componentInstance.submit();
    expect((update.mock.calls[0] as unknown[])[0]).toMatchObject({ countryId: null, stateId: null });
  });

  it('shows the legacy state text as a read-only hint while no state is linked', () => {
    const { el } = render(settings({ state: 'Kerla' }));
    expect(el.querySelector('[data-testid="geo-legacy"]')?.textContent).toContain('Kerla');
    expect(el.querySelector('input[formControlName="state"]')).toBeNull();
  });
});

describe('SettingsPage tax and discount fields (TP-1)', () => {
  const body = (update: ReturnType<typeof vi.fn>) => (update.mock.calls[0] as unknown[])[0] as Record<string, unknown>;

  it('loads the price basis and the discount cap', () => {
    const { el } = render(settings({ sellingPricesIncludeTax: false, maxBillDiscountPercent: 15 }));
    expect((el.querySelector('[data-testid="prices-include-tax"]') as HTMLInputElement).checked).toBe(false);
    expect((el.querySelector('[data-testid="max-bill-discount"]') as HTMLInputElement).value).toBe('15');
  });

  it('always posts both fields; an empty cap posts null (no cap)', () => {
    const { fixture, update } = render(settings());
    fixture.componentInstance.submit();
    expect(body(update)).toMatchObject({ sellingPricesIncludeTax: true, maxBillDiscountPercent: null });
    expect('maxBillDiscountPercent' in body(update)).toBe(true);
  });

  it('posts the chosen basis and cap', () => {
    const { fixture, update } = render(settings());
    fixture.componentInstance.form.patchValue({ sellingPricesIncludeTax: false, maxBillDiscountPercent: 12.5 });
    fixture.componentInstance.submit();
    expect(body(update)).toMatchObject({ sellingPricesIncludeTax: false, maxBillDiscountPercent: 12.5 });
  });

  it('rejects a cap outside 0-100 without calling the API', () => {
    const { fixture, update } = render(settings());
    fixture.componentInstance.form.patchValue({ maxBillDiscountPercent: 101 });
    fixture.componentInstance.submit();
    expect(update).not.toHaveBeenCalled();
    fixture.componentInstance.form.patchValue({ maxBillDiscountPercent: -1 });
    fixture.componentInstance.submit();
    expect(update).not.toHaveBeenCalled();
  });

  it('maps a server error on maxBillDiscountPercent onto the field', () => {
    const err = new HttpErrorResponse({ status: 400, error: { errors: { MaxBillDiscountPercent: ['Must be between 0 and 100.'] } } });
    const { fixture, el } = render(settings(), vi.fn(() => throwError(() => err)));
    fixture.componentInstance.submit();
    fixture.detectChanges();
    expect(el.textContent).toContain('Must be between 0 and 100.');
  });
});

describe('SettingsPage notification retention (NT-D31/NT-D49)', () => {
  const days = (v: unknown) => {
    const r = render(settings());
    r.fixture.componentInstance.form.controls.notificationRetentionDays.setValue(v as number);
    return r;
  };

  it('loads the value, defaulting to 90 when the server omits it', () => {
    const { fixture, el } = render(settings({ notificationRetentionDays: 30 }));
    expect((el.querySelector('[data-testid="notification-retention-days"]') as HTMLInputElement).value).toBe('30');
    TestBed.resetTestingModule();
    const missing = render(settings());
    expect(missing.fixture.componentInstance.form.controls.notificationRetentionDays.value).toBe(90);
    void fixture;
  });

  it('accepts 7 and 365, rejects 6, 366 and non-integers', () => {
    for (const [v, ok] of [[7, true], [365, true], [6, false], [366, false], [10.5, false], [null, false]] as const) {
      TestBed.resetTestingModule();
      expect(days(v).fixture.componentInstance.form.controls.notificationRetentionDays.valid, `${v}`).toBe(ok);
    }
  });

  it('does not call the API with an invalid value', () => {
    const { fixture, update } = days(6);
    fixture.componentInstance.submit();
    expect(update).not.toHaveBeenCalled();
  });

  it('sends the value on save', () => {
    const { fixture, update } = days(45);
    fixture.componentInstance.submit();
    expect(update).toHaveBeenCalledWith(expect.objectContaining({ notificationRetentionDays: 45 }));
  });

  it('maps a 400 on notificationRetentionDays onto the control', () => {
    const err = new HttpErrorResponse({ status: 400, error: { title: 'x', errors: { NotificationRetentionDays: ['Must be between 7 and 365.'] } } });
    const { fixture, el } = render(settings(), vi.fn(() => throwError(() => err)));
    fixture.componentInstance.submit();
    fixture.detectChanges();
    expect(fixture.componentInstance.form.controls.notificationRetentionDays.errors?.['server']).toBe('Must be between 7 and 365.');
    expect(el.textContent).toContain('Must be between 7 and 365.');
  });

  it('is read-only without Masters.Edit', () => {
    const { fixture } = render(settings(), undefined, false);
    expect(fixture.componentInstance.form.controls.notificationRetentionDays.disabled).toBe(true);
  });
});

describe('SettingsPage GST registration type (PD-D24, AC18)', () => {
  it('loads Regular by default, offers Regular/Composition and posts the choice', () => {
    const { fixture, el, update } = render(settings());
    const select = el.querySelector('[data-testid="gst-registration-type"]') as HTMLSelectElement;
    expect(select.value).toBe('Regular');
    expect(Array.from(select.options).map((o) => o.value)).toEqual(['Regular', 'Composition']);
    fixture.componentInstance.form.controls.gstRegistrationType.setValue('Composition');
    fixture.componentInstance.submit();
    expect(update).toHaveBeenCalledWith(expect.objectContaining({ gstRegistrationType: 'Composition' }));
  });

  it('shows the stored Composition value and has no print settings fields (AC18)', () => {
    const { el } = render(settings({ gstRegistrationType: 'Composition' }));
    expect((el.querySelector('[data-testid="gst-registration-type"]') as HTMLSelectElement).value).toBe('Composition');
    expect(el.textContent).not.toMatch(/footer|terms|signature|logo/i);
  });
});

describe('SettingsPage MRP policy (R3a)', () => {
  const body = (update: ReturnType<typeof vi.fn>) => (update.mock.calls[0] as unknown[])[0] as Record<string, unknown>;

  it('defaults "Block sales above MRP" to off and posts the chosen value', () => {
    const { fixture, el, update } = render(settings());
    const box = el.querySelector('[data-testid="block-above-mrp"]') as HTMLInputElement;
    expect(box.checked).toBe(false);
    fixture.componentInstance.form.patchValue({ blockSalesAboveMrp: true });
    fixture.componentInstance.submit();
    expect(body(update)).toMatchObject({ blockSalesAboveMrp: true });
  });

  it('loads an enabled policy', () => {
    const { el } = render(settings({ blockSalesAboveMrp: true }));
    expect((el.querySelector('[data-testid="block-above-mrp"]') as HTMLInputElement).checked).toBe(true);
  });
});
