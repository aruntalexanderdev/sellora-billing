import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { ContextService } from '../../core/context/context.service';
import { searchParams, SearchService } from './search.service';

describe('SearchService', () => {
  const companyView = signal(false);
  let http: HttpTestingController;

  beforeEach(() => {
    companyView.set(false);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), { provide: ContextService, useValue: { companyView } }],
    });
    http = TestBed.inject(HttpTestingController);
  });

  it('sends q only in the branch view', () => {
    TestBed.inject(SearchService).search('INV-1').subscribe();
    const req = http.expectOne((r) => r.url.endsWith('/search'));
    expect(req.request.params.get('q')).toBe('INV-1');
    expect(req.request.params.has('scope')).toBe(false);
    req.flush({ groups: [], partial: false, barcodeProductId: null });
  });

  it('adds scope=company while the Company view is on', () => {
    companyView.set(true);
    TestBed.inject(SearchService).search('rice').subscribe();
    const req = http.expectOne((r) => r.url.endsWith('/search'));
    expect(req.request.params.get('scope')).toBe('company');
    req.flush({ groups: [], partial: false, barcodeProductId: null });
  });

  it('builds the types list', () => {
    expect(searchParams('x', false, ['invoices', 'products'])).toEqual({ q: 'x', types: 'invoices,products' });
  });
});
