import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { UsersService } from '../../administration/users/users.service';
import { ReportsService } from '../reports.service';
import type { AboveMrpSalesRow } from '../reports.models';
import { AboveMrpSalesReport } from './above-mrp-sales-report';

const row = (extra: Partial<AboveMrpSalesRow> = {}): AboveMrpSalesRow => ({
  salesInvoiceId: 'i1', invoiceNo: 'INV-1', invoiceDate: '2026-12-01', branchName: 'Main', userName: 'Asha Rao', productName: 'Pen', unitCode: 'pc',
  qty: 3, mrp: 100, price: 105, excessPerUnit: 5, excessAmount: 15, reason: 'old stock', status: 'Completed', ...extra,
});

function setup(opts: { items?: AboveMrpSalesRow[]; users?: boolean; fail?: boolean } = {}) {
  const aboveMrpSales = vi.fn((_query: Record<string, unknown>) => (opts.fail ? throwError(() => ({ status: 500, error: { title: 'boom' } })) : of({ items: opts.items ?? [row()], total: (opts.items ?? [row()]).length, page: 1, pageSize: 20 })));
  const list = vi.fn(() => of({ items: [{ id: 'u1', firstName: 'Asha', lastName: 'Rao' }], total: 1, page: 1, pageSize: 100 }));
  TestBed.configureTestingModule({
    providers: [
      ...provideScopeStubs(),
      { provide: ReportsService, useValue: { aboveMrpSales } },
      { provide: UsersService, useValue: { list } },
      { provide: AuthService, useValue: { hasPermission: () => false, hasAnyPermission: () => !!opts.users } },
    ],
  });
  const c = TestBed.createComponent(AboveMrpSalesReport).componentInstance;
  c.ngOnInit();
  return { c, aboveMrpSales, list };
}
const text = (c: AboveMrpSalesReport, r: number) => c.rows()[r].cells.map((x) => (x as { text: string }).text);

describe('AboveMrpSalesReport', () => {
  it('loads the first page and maps the row to table cells matching the columns', () => {
    const { c, aboveMrpSales } = setup();
    expect(aboveMrpSales).toHaveBeenCalledWith(expect.objectContaining({ page: 1, pageSize: 20 }));
    expect(c.state()).toBe('ready');
    expect(c.rows()[0].cells).toHaveLength(c.cols().length);
    const t = text(c, 0);
    expect(t).toContain('INV-1');
    expect(t).toContain('₹100.00');
    expect(t).toContain('₹105.00');
    expect(t).toContain('₹5.00');
    expect(t).toContain('₹15.00');
    expect(t).toContain('old stock');
  });

  it('shows a dash when there is no reason', () => {
    const { c } = setup({ items: [row({ reason: null })] });
    expect(text(c, 0)).toContain('—');
  });

  it('sends filters and goes back to page 1 when a filter changes', () => {
    const { c, aboveMrpSales } = setup({ users: true });
    c.onPageChange(2);
    c.onDateFromChange('2026-12-01');
    c.onUserChange('u1');
    c.onSearch('pen');
    const last = aboveMrpSales.mock.calls.at(-1)![0];
    expect(last).toMatchObject({ dateFrom: '2026-12-01', userId: 'u1', search: 'pen', page: 1 });
  });

  it('loads users for the filter with a users permission', () => {
    const { c, list } = setup({ users: true });
    expect(list).toHaveBeenCalled();
    expect(c.canFilterUsers()).toBe(true);
  });

  it('hides the user filter without a users permission', () => {
    const { c, list } = setup({ users: false });
    expect(list).not.toHaveBeenCalled();
    expect(c.canFilterUsers()).toBe(false);
  });

  it('shows the error state when the load fails', () => {
    const { c } = setup({ fail: true });
    expect(c.state()).toBe('error');
    expect(c.errorMessage()).toBeTruthy();
  });
});
