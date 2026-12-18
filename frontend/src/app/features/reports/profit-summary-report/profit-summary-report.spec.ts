import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { describe, expect, it } from 'vitest';
import { provideScopeStubs } from '../../../shared/scope/scope-testing';
import { ReportsService } from '../reports.service';
import { ProfitSummaryReport } from './profit-summary-report';

describe('ProfitSummaryReport cost variance (R3c)', () => {
  it('shows the cost variance beside the cost of goods sold', () => {
    const summary = { dateFrom: null, dateTo: null, invoiceCount: 2, salesRevenue: 1000, costOfGoodsSold: 600, grossProfit: 400, grossMarginPercent: 40, includesTotal: true, costVariance: 125 };
    TestBed.configureTestingModule({ providers: [...provideScopeStubs(), { provide: ReportsService, useValue: { profitSummary: () => of(summary) } }] });
    const fixture = TestBed.createComponent(ProfitSummaryReport);
    fixture.detectChanges();
    const card = (fixture.nativeElement as HTMLElement).querySelector('[data-testid="cost-variance-card"]');
    expect(card?.textContent).toContain('Cost variance');
    expect(card?.textContent).toContain('125');
  });
});
