import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { ToastService } from '../../shared/ui/toast/toast.service';
import { PlatformCompanyFeatures } from './platform-company-features';
import type { CompanyFeature } from './platform.models';
import { PlatformService } from './platform.service';

const feature = (over: Partial<CompanyFeature> = {}): CompanyFeature => ({
  code: 'GlobalSearch', label: 'Global search', description: 'Header search', isEnabled: false, updatedAt: null, updatedByUserId: null, ...over,
});

function mount() {
  const service = { companyFeatures: vi.fn().mockReturnValue(of([feature()])), setCompanyFeature: vi.fn().mockReturnValue(of(undefined)) };
  TestBed.configureTestingModule({
    providers: [{ provide: PlatformService, useValue: service }, { provide: ToastService, useValue: { show: vi.fn(), error: vi.fn() } }],
  });
  const f = TestBed.createComponent(PlatformCompanyFeatures);
  f.componentRef.setInput('companyId', 'co1');
  f.componentRef.setInput('companyName', 'Acme');
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, service };
}

describe('PlatformCompanyFeatures', () => {
  it('lists the catalogue for the company', () => {
    const { el, service } = mount();
    expect(service.companyFeatures).toHaveBeenCalledWith('co1');
    expect(el.textContent).toContain('Global search');
    expect(el.textContent).toContain('Disabled');
  });

  it('the toggle requires a reason before the PUT is sent', () => {
    const { f, el, service } = mount();
    (el.querySelector('.feature-row button') as HTMLButtonElement).click();
    f.detectChanges();
    const confirm = Array.from(el.querySelectorAll('app-reason-prompt button')).find((b) => b.textContent?.trim() === 'Enable') as HTMLButtonElement;
    confirm.click();
    f.detectChanges();
    expect(service.setCompanyFeature).not.toHaveBeenCalled();
    expect(el.textContent).toContain('A reason is required');

    const area = el.querySelector('app-reason-prompt textarea') as HTMLTextAreaElement;
    area.value = 'Pilot with the owner';
    area.dispatchEvent(new Event('input'));
    f.detectChanges();
    confirm.click();
    expect(service.setCompanyFeature).toHaveBeenCalledWith('co1', 'GlobalSearch', { isEnabled: true, reason: 'Pilot with the owner' });
  });
});
