import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../environments/environment';
import { NotificationsService } from './notifications.service';

const BASE = `${environment.apiBaseUrl}/notifications`;

describe('NotificationsService (API contract)', () => {
  let service: NotificationsService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(NotificationsService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('lists with tab, page and pageSize query params and defaults to all / 1 / 50', () => {
    service.list().subscribe();
    const dflt = http.expectOne((r) => r.url === BASE);
    expect(dflt.request.method).toBe('GET');
    expect(dflt.request.params.get('tab')).toBe('all');
    expect(dflt.request.params.get('page')).toBe('1');
    expect(dflt.request.params.get('pageSize')).toBe('50');
    dflt.flush({ items: [], total: 0, page: 1, pageSize: 50 });

    service.list('masters', 3, 100).subscribe();
    const req = http.expectOne((r) => r.url === BASE);
    expect(req.request.params.get('tab')).toBe('masters');
    expect(req.request.params.get('page')).toBe('3');
    expect(req.request.params.get('pageSize')).toBe('100');
    req.flush({ items: [], total: 0, page: 3, pageSize: 100 });
  });

  it('reads one item, the unread count, the pending actions and the deep-link target from their routes', () => {
    service.get('n1').subscribe();
    expect(http.expectOne(`${BASE}/n1`).request.method).toBe('GET');

    service.unreadCount().subscribe();
    expect(http.expectOne(`${BASE}/unread-count`).request.method).toBe('GET');

    service.pendingActions().subscribe();
    expect(http.expectOne(`${BASE}/pending-actions`).request.method).toBe('GET');

    service.target('n1').subscribe();
    expect(http.expectOne(`${BASE}/n1/target`).request.method).toBe('GET');
  });

  it('marks one item read with POST {id}/read and a batch with POST /read { ids }', () => {
    service.markRead('n1').subscribe();
    const one = http.expectOne(`${BASE}/n1/read`);
    expect(one.request.method).toBe('POST');
    one.flush(null);

    service.markManyRead(['a', 'b']).subscribe();
    const many = http.expectOne(`${BASE}/read`);
    expect(many.request.method).toBe('POST');
    expect(many.request.body).toEqual({ ids: ['a', 'b'] });
    many.flush(null);
  });

  it('posts read-all with the newest seen PublishedAt as upTo, or null', () => {
    service.readAll('2026-12-01T10:00:00Z').subscribe();
    const withMark = http.expectOne(`${BASE}/read-all`);
    expect(withMark.request.method).toBe('POST');
    expect(withMark.request.body).toEqual({ upTo: '2026-12-01T10:00:00Z' });
    withMark.flush(null);

    service.readAll(null).subscribe();
    const none = http.expectOne(`${BASE}/read-all`);
    expect(none.request.body).toEqual({ upTo: null });
    none.flush(null);
  });
});
