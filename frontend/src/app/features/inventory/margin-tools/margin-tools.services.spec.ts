import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../../../environments/environment';
import { ContextService } from '../../../core/context/context.service';
import { PurchaseChargeTypesService } from '../../purchases/purchase-charge-types.service';
import { ReportsService } from '../../reports/reports.service';
import { BulkPriceService } from './bulk-price.service';
import { MarkupRulesService } from './markup-rules.service';

const API = environment.apiBaseUrl;

describe('R3c HTTP services', () => {
  let http: HttpTestingController;
  let companyView = false;

  beforeEach(() => {
    companyView = false;
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: ContextService, useValue: { companyViewActive: () => companyView } }],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('BulkPriceService posts the preview, caps the page size at 100 and sends only the chosen row filters', () => {
    const service = TestBed.inject(BulkPriceService);

    service.lines('b1', { page: 3, pageSize: 500, status: 'Stale' }).subscribe();
    const lines = http.expectOne((r) => r.url === `${API}/pricing/bulk/previews/b1/lines`);
    expect(lines.request.method).toBe('GET');
    expect(lines.request.params.get('pageSize')).toBe('100');
    expect(lines.request.params.get('page')).toBe('3');
    expect(lines.request.params.get('status')).toBe('Stale');
    expect(lines.request.params.has('flag')).toBe(false);
    lines.flush({ items: [], total: 0, page: 3, pageSize: 100 });

    service.apply('b1', { acknowledgeBelowCost: true }).subscribe();
    const apply = http.expectOne(`${API}/pricing/bulk/b1/apply`);
    expect(apply.request.method).toBe('POST');
    expect(apply.request.body).toEqual({ acknowledgeBelowCost: true });
    apply.flush({ applied: 0, stale: 0, unchanged: 0, skipped: 0, failed: [] });

    service.list().subscribe();
    const list = http.expectOne((r) => r.url === `${API}/pricing/bulk`);
    expect([list.request.params.get('page'), list.request.params.get('pageSize')]).toEqual(['1', '20']);
    list.flush({ items: [], total: 0, page: 1, pageSize: 20 });

    service.get('b9').subscribe();
    http.expectOne(`${API}/pricing/bulk/b9`).flush({});
  });

  it('MarkupRulesService lists with category and active filters, and deactivates with DELETE', () => {
    const service = TestBed.inject(MarkupRulesService);

    service.list({ categoryId: 'c1', active: false }).subscribe();
    const list = http.expectOne((r) => r.url === `${API}/markup-rules`);
    expect(list.request.params.get('categoryId')).toBe('c1');
    expect(list.request.params.get('active')).toBe('false'); // false is a real filter, not "unset"
    list.flush([]);

    service.list().subscribe();
    const all = http.expectOne((r) => r.url === `${API}/markup-rules`);
    expect(all.request.params.keys()).toEqual([]);
    all.flush([]);

    service.deactivate('r1').subscribe();
    const del = http.expectOne(`${API}/markup-rules/r1`);
    expect(del.request.method).toBe('DELETE');
    del.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('PurchaseChargeTypesService asks for inactive types only on request', () => {
    const service = TestBed.inject(PurchaseChargeTypesService);

    service.list().subscribe();
    expect(http.expectOne((r) => r.url === `${API}/purchase-charge-types`).request.params.keys()).toEqual([]);
    http.match(() => true).forEach((r) => r.flush([]));
    service.list(true).subscribe();
    const all = http.expectOne((r) => r.url === `${API}/purchase-charge-types`);
    expect(all.request.params.get('includeInactive')).toBe('true');
    all.flush([]);
  });

  it('ReportsService.priceChanges sends the required range, paging and every filter that is set (including the row scope)', () => {
    const service = TestBed.inject(ReportsService);

    service.priceChanges({ dateFrom: '2026-12-01', dateTo: '2026-12-31', priceScope: 'branch', batchId: 'b1', level: 'Wholesale', source: 'Bulk', productId: null } as never).subscribe();

    const req = http.expectOne((r) => r.url === `${API}/reports/price-changes`);
    expect(Object.fromEntries(req.request.params.keys().map((k) => [k, req.request.params.get(k)]))).toEqual({
      dateFrom: '2026-12-01', dateTo: '2026-12-31', page: '1', pageSize: '20', priceScope: 'branch', batchId: 'b1', level: 'Wholesale', source: 'Bulk',
    });
    req.flush({ items: [], total: 0, page: 1, pageSize: 20 });
  });

  it('ReportsService.costVariances adds the Company view only when it is active for Reports.Profit', () => {
    const service = TestBed.inject(ReportsService);

    service.costVariances({ dateFrom: '2026-12-01', dateTo: '2026-12-31', sourceType: 'LandedCost' } as never).subscribe();
    const own = http.expectOne((r) => r.url === `${API}/reports/cost-variances`);
    expect(own.request.params.has('scope')).toBe(false);
    expect(own.request.params.get('sourceType')).toBe('LandedCost');
    own.flush({ page: { items: [], total: 0, page: 1, pageSize: 20 }, totalAmount: 0 });

    companyView = true;
    service.costVariances({ dateFrom: '2026-12-01', dateTo: '2026-12-31' } as never).subscribe();
    const company = http.expectOne((r) => r.url === `${API}/reports/cost-variances`);
    expect(company.request.params.get('scope')).toBe('company');
    company.flush({ page: { items: [], total: 0, page: 1, pageSize: 20 }, totalAmount: 0 });
  });
});
