import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { problemText } from '../../../shared/scope/problem-text';
import { LoadError } from '../../../shared/scope/load-error';
import { UiBadge } from '../../../shared/ui/badge/badge';
import { UiButton } from '../../../shared/ui/button/button';
import { CostAdjustmentsService } from '../cost-adjustments.service';
import { formatAmount } from '../purchase-charges';
import type { CostAdjustmentListItem, PurchaseCostAdjustmentKind } from '../purchase-charges.models';

const PAGE_SIZE = 20;

/** R3c: every landed-cost adjustment (Purchase.View), newest first. */
@Component({
  selector: 'app-cost-adjustment-list',
  standalone: true,
  imports: [DatePipe, RouterLink, UiBadge, UiButton, LoadError],
  templateUrl: './cost-adjustment-list.html',
  styleUrl: '../../inventory/margin-tools/margin-tools.scss',
})
export class CostAdjustmentList implements OnInit {
  private readonly service = inject(CostAdjustmentsService);
  readonly money = formatAmount;

  readonly items = signal<CostAdjustmentListItem[]>([]);
  readonly total = signal(0);
  readonly page = signal(1);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);
  readonly kind = signal<PurchaseCostAdjustmentKind | ''>('');
  readonly dateFrom = signal('');
  readonly dateTo = signal('');
  readonly hasMore = computed(() => this.page() * PAGE_SIZE < this.total());

  ngOnInit(): void {
    this.load(1);
  }

  setKind(v: string): void {
    this.kind.set(v as PurchaseCostAdjustmentKind | '');
    this.load(1);
  }

  setFrom(v: string): void {
    this.dateFrom.set(v);
    this.load(1);
  }

  setTo(v: string): void {
    this.dateTo.set(v);
    this.load(1);
  }

  load(page: number): void {
    this.loading.set(true);
    this.error.set(null);
    this.service.list({ kind: this.kind() || null, dateFrom: this.dateFrom() || undefined, dateTo: this.dateTo() || undefined, page, pageSize: PAGE_SIZE }).subscribe({
      next: (r) => {
        this.items.set(r.items);
        this.total.set(r.total);
        this.page.set(page);
        this.loading.set(false);
      },
      error: (err) => {
        this.error.set(problemText(err, 'Could not load the landed-cost adjustments.'));
        this.loading.set(false);
      },
    });
  }
}
