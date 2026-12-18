import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap } from '@angular/router';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../../core/auth/auth.service';
import { PriceLevelsService } from '../../../../shared/pricing/price-levels';
import { GeoService } from '../../../../shared/geo/geo.service';
import { ToastService } from '../../../../shared/ui/toast/toast.service';
import { SettingsService } from '../../../masters/settings/settings.service';
import type { CustomerItem } from '../customers.models';
import { CustomersService } from '../customers.service';
import { CustomerForm } from './customer-form';

const customer = (o: Partial<CustomerItem> = {}): CustomerItem => ({
  id: 'c1', name: 'Acme', phone: null, address: null, isWalkIn: false, isActive: true, countryId: null, countryName: null, stateId: null, stateName: null, ...o,
});

function mount(id: string | null, loaded = customer(), settingsCountry: string | null = 'in', canViewSettings = true) {
  const service = { get: vi.fn(() => of(loaded)), create: vi.fn(() => of(customer())), update: vi.fn(() => of(customer())) };
  const settings = { get: vi.fn(() => of({ countryId: settingsCountry })) };
  TestBed.configureTestingModule({
    imports: [CustomerForm],
    providers: [
      { provide: CustomersService, useValue: service },
      { provide: SettingsService, useValue: settings },
      { provide: PriceLevelsService, useValue: { list: () => of([{ code: 'Retail', name: 'Retail', sortOrder: 0 }, { code: 'Wholesale', name: 'Wholesale', sortOrder: 1 }, { code: 'Special', name: 'Special', sortOrder: 2 }]) } },
      { provide: AuthService, useValue: { hasPermission: () => canViewSettings } },
      { provide: GeoService, useValue: { lookupCountries: () => of([{ id: 'in', code: 'IN', name: 'India' }]), lookupStates: () => of([]) } },
      { provide: Router, useValue: { navigateByUrl: vi.fn() } },
      { provide: ToastService, useValue: { show: vi.fn() } },
      { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap(id ? { id } : {}) } } },
    ],
  });
  const fixture = TestBed.createComponent(CustomerForm);
  fixture.detectChanges();
  return { component: fixture.componentInstance, service, settings, fixture };
}

describe('CustomerForm country/state', () => {
  it('new customer defaults to the Business Settings country with no state (D7)', () => {
    const { component } = mount(null);
    expect(component.form.controls.countryId.value).toBe('in');
    expect(component.form.controls.stateId.value).toBe('');
  });

  it('does not query settings without Masters.View, nor for edits', () => {
    expect(mount(null, customer(), 'in', false).settings.get).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    expect(mount('c1').settings.get).not.toHaveBeenCalled();
  });

  it('the default can be changed and the payload carries countryId/stateId', () => {
    const { component, service } = mount(null);
    component.form.patchValue({ name: 'New', countryId: 'ae', stateId: 'du' });
    component.submit();
    expect(service.create).toHaveBeenCalledWith(expect.objectContaining({ name: 'New', countryId: 'ae', stateId: 'du' }));
  });

  it('edit loads stored links and posts them back; clearing the country posts nulls (D22)', () => {
    const { component, service } = mount('c1', customer({ countryId: 'in', countryName: 'India', stateId: 'kl', stateName: 'Kerala' }));
    expect(component.storedState()).toEqual({ id: 'kl', name: 'Kerala' });
    component.submit();
    expect(service.update).toHaveBeenLastCalledWith('c1', expect.objectContaining({ countryId: 'in', stateId: 'kl' }));
    component.form.patchValue({ countryId: '' });
    component.submit();
    expect(service.update).toHaveBeenLastCalledWith('c1', expect.objectContaining({ countryId: null, stateId: null }));
  });
});

describe('CustomerForm GSTIN (PD-D28)', () => {
  it('posts the GSTIN upper-cased and trimmed; blank posts null', () => {
    const { component, service } = mount(null);
    component.form.patchValue({ name: 'Acme', gstin: ' 27abcde1234f1z5 ' });
    expect(component.form.controls.gstin.valid).toBe(true);
    component.submit();
    expect(service.create).toHaveBeenLastCalledWith(expect.objectContaining({ gstin: '27ABCDE1234F1Z5' }));
    component.form.patchValue({ gstin: '' });
    component.submit();
    expect(service.create).toHaveBeenLastCalledWith(expect.objectContaining({ gstin: null }));
  });

  it('rejects a malformed GSTIN client-side and does not call the API', () => {
    const { component, service, fixture } = mount(null);
    component.form.patchValue({ name: 'Acme', gstin: '27ABC' });
    component.submit();
    fixture.detectChanges();
    expect(service.create).not.toHaveBeenCalled();
    expect(fixture.nativeElement.querySelector('[data-testid="customer-gstin-error"]')?.textContent).toContain('15-character');
  });

  it('loads the stored GSTIN on edit and maps a server Gstin error onto the field', () => {
    const { component, service } = mount('c1', customer({ gstin: '27ABCDE1234F1Z5' }));
    expect(component.form.controls.gstin.value).toBe('27ABCDE1234F1Z5');
    service.update.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { Gstin: ['Enter a valid 15-character GSTIN.'] } } })) as never);
    component.submit();
    expect(component.form.controls.gstin.errors).toEqual({ server: 'Enter a valid 15-character GSTIN.' });
  });
});

describe('CustomerForm price level (R3b)', () => {
  it('a new customer defaults to Retail and posts the chosen level', () => {
    const { component, service } = mount(null);
    expect(component.form.controls.defaultPriceLevel.value).toBe('Retail');
    component.form.patchValue({ name: 'Trader', defaultPriceLevel: 'Wholesale' });
    component.submit();
    expect(service.create).toHaveBeenCalledWith(expect.objectContaining({ defaultPriceLevel: 'Wholesale' }));
  });

  it('edit loads the stored level', () => {
    const { component } = mount('c1', customer({ defaultPriceLevel: 'Special' }));
    expect(component.form.controls.defaultPriceLevel.value).toBe('Special');
  });

  it('the walk-in customer is locked to Retail with a hint', () => {
    const { component, fixture, service } = mount('c1', customer({ isWalkIn: true, defaultPriceLevel: 'Wholesale' }));
    fixture.detectChanges();
    expect(component.form.controls.defaultPriceLevel.disabled).toBe(true);
    expect(component.form.controls.defaultPriceLevel.value).toBe('Retail');
    expect((fixture.nativeElement as HTMLElement).querySelector('[data-testid="walkin-level-hint"]')).not.toBeNull();
    component.submit();
    expect(service.update).toHaveBeenCalledWith('c1', expect.objectContaining({ defaultPriceLevel: 'Retail' }));
  });

  it('maps a server error on defaultPriceLevel onto the control', () => {
    const { component, service, fixture } = mount('c1');
    service.update.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 400, error: { errors: { defaultPriceLevel: ['Select a valid price level.'] } } })) as never);
    component.submit();
    fixture.detectChanges();
    expect(component.form.controls.defaultPriceLevel.errors?.['server']).toBe('Select a valid price level.');
  });
});
