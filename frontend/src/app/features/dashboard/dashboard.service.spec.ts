import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ContextService } from '../../core/context/context.service';
import { API, layoutOf } from './dashboard-testing';
import { DashboardService } from './dashboard.service';

function setup(companyView: boolean) {
  const view = signal(companyView);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: ContextService, useValue: { companyViewActive: (code: string) => view() && code === 'Reports.Sales' } },
    ],
  });
  return { service: TestBed.inject(DashboardService), http: TestBed.inject(HttpTestingController) };
}

describe('DashboardService', () => {
  it('reads, saves and resets the layout', () => {
    const { service, http } = setup(false);
    service.layout().subscribe();
    expect(http.expectOne(`${API}/layout`).request.method).toBe('GET');

    const body = { version: 1, widgets: [{ key: 'today-sales', size: 'S' as const }] };
    service.saveLayout(body).subscribe();
    const put = http.expectOne(`${API}/layout`);
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual(body);
    put.flush(layoutOf(['today-sales']));

    service.resetLayout().subscribe();
    expect(http.expectOne(`${API}/layout`).request.method).toBe('DELETE');
  });

  it('calls the widget route without a scope in the branch view', () => {
    const { service, http } = setup(false);
    service.widget('low-stock').subscribe();
    const req = http.expectOne((r) => r.url === `${API}/widgets/low-stock`);
    expect(req.request.params.has('scope')).toBe(false);
  });

  it('adds scope=company when the Company view is active', () => {
    const { service, http } = setup(true);
    service.widget('low-stock').subscribe();
    const req = http.expectOne((r) => r.url === `${API}/widgets/low-stock`);
    expect(req.request.params.get('scope')).toBe('company');
  });
});
